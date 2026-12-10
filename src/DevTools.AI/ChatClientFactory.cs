using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using OpenAI;

namespace DevTools.AI;

/// <summary>Turns a provider config into an <see cref="IChatClient"/>. Tests and the Playwright run swap in a fake.</summary>
// DEV NOTE: IChatClient (Microsoft.Extensions.AI) is the one interface every provider SDK adapts to — think of
// Go's database/sql driver interface, or the Vercel AI SDK's provider abstraction in TS. The tracker code only
// sees IChatClient, so adding a provider is one more case here.
public interface IChatClientFactory
{
    IChatClient Create(AiProviderConfig config);
}

public sealed class ChatClientFactory : IChatClientFactory
{
    /// <summary>The SDKs retry 429 and 5xx on their own; one retry keeps a failure from taking minutes.</summary>
    private const int MaxRetries = 1;

    public IChatClient Create(AiProviderConfig config) => config.Provider switch
    {
        // The official Anthropic SDK; AsIChatClient comes with it.
        AiProvider.Claude => new AnthropicClient(new ClientOptions { ApiKey = config.ApiKey, MaxRetries = MaxRetries })
            .AsIChatClient(config.Model),

        AiProvider.OpenAI => CreateOpenAI(config),

        // Azure AI Foundry speaks the OpenAI API on its /openai/v1 endpoint, so it is the same client pointed elsewhere.
        // The "model" is the deployment name.
        AiProvider.AzureFoundry => new OpenAIClient(
                new ApiKeyCredential(config.ApiKey),
                new OpenAIClientOptions { Endpoint = FoundryEndpoint(config.Endpoint), RetryPolicy = new ClientRetryPolicy(MaxRetries) })
            .GetChatClient(config.Model).AsIChatClient(),

        // Ollama, LM Studio, llama.cpp and vLLM all serve the OpenAI Chat Completions API, so a local model is the
        // OpenAI client once more, pointed at localhost. The SDK refuses an empty key and local servers ignore it,
        // so a placeholder stands in. The network timeout covers a cold model load.
        AiProvider.Local => Local(config),

        _ => throw new ArgumentOutOfRangeException(nameof(config)),
    };

    /// <summary>
    /// OpenAI, on one of its two APIs, chosen by the Thinking switch in Settings (on by default):
    /// on → the Responses API (<c>/v1/responses</c>), where reasoning models can think and call tools in the same
    /// request; off → Chat Completions (<c>/v1/chat/completions</c>) with <c>"reasoning_effort": "none"</c>, the faster
    /// path. Chat Completions refuses function tools together with reasoning on newer models, hence the split.
    /// </summary>
    /// <param name="config">The key, model and Thinking switch.</param>
    /// <param name="endpoint">Tests point this at a loopback server; null is api.openai.com.</param>
    // DEV NOTE: both branches return the same IChatClient, so the tracker, the tool loop and the tests don't know
    // which API is underneath — like returning a different struct behind the same Go interface.
    public static IChatClient CreateOpenAI(AiProviderConfig config, Uri? endpoint = null)
    {
        var options = new OpenAIClientOptions { RetryPolicy = new ClientRetryPolicy(MaxRetries) };
        if (endpoint is not null)
        {
            options.Endpoint = endpoint;
        }

        var client = new OpenAIClient(new ApiKeyCredential(config.ApiKey), options);
        if (!config.Thinking)
        {
            return client.GetChatClient(config.Model).AsIChatClient().AsBuilder().ConfigureOptions(NoThinking).Build();
        }

        // DEV NOTE: the .NET SDK (OpenAI 2.15) still marks its Responses client as experimental (OPENAI001), so the
        // build refuses it unless told otherwise. The HTTP API itself is OpenAI's stable, recommended one; only the C#
        // surface may still change. Suppressed here alone, like a scoped `//nolint` in Go or `// @ts-expect-error`.
#pragma warning disable OPENAI001
        return client.GetResponsesClient().AsIChatClient(config.Model);
#pragma warning restore OPENAI001
    }

    private static IChatClient Local(AiProviderConfig config)
    {
        var client = new OpenAIClient(
                new ApiKeyCredential(string.IsNullOrEmpty(config.ApiKey) ? NoKey : config.ApiKey),
                new OpenAIClientOptions
                {
                    Endpoint = LocalEndpoint(config.Endpoint),
                    RetryPolicy = new ClientRetryPolicy(MaxRetries),
                    NetworkTimeout = AiProviders.Timeout(AiProvider.Local),
                })
            .GetChatClient(config.Model).AsIChatClient();

        // The Thinking switch in Settings (on by default).
        return config.Thinking ? client : client.AsBuilder().ConfigureOptions(NoThinking).Build();
    }

    /// <summary>
    /// Asks a local or OpenAI model not to "think" before answering (<c>"reasoning_effort": "none"</c>) unless the caller chose an
    /// effort. Measured with qwen3:8b on an RTX 3060 over the 20-capture evaluation set: thinking on passed 19/20 at
    /// ~13 s a capture; off passed 17–18/20 at ~2.6 s and kept missing captures that name several things at once.
    /// Hence a switch, on by default. Servers and models that do not reason ignore the field.
    /// </summary>
    // DEV NOTE: ConfigureOptions is middleware that edits every request's options — like an axios request
    // interceptor in TS, or an http.RoundTripper wrapper in Go that sets a header.
    private static void NoThinking(ChatOptions options) =>
        options.Reasoning ??= new ReasoningOptions { Effort = ReasoningEffort.None };

    /// <summary>The key sent to a local server that has no auth.</summary>
    public const string NoKey = "local";

    /// <summary>
    /// Accepts <c>http</c> or <c>https</c>. A bare host such as <c>http://localhost:11434</c> gets <c>/v1</c>; any other
    /// path is kept as typed (some servers live under a prefix). Always ends with <c>/</c> so relative paths append.
    /// </summary>
    public static Uri LocalEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The local server endpoint must be an http(s) URL such as http://localhost:11434/v1.");
        }

        // DEV NOTE: Ollama and LM Studio listen on 127.0.0.1 only. "localhost" resolves to ::1 first on Windows, and
        // that refused IPv6 connect costs ~2 s on every new connection before .NET falls back to IPv4 (measured:
        // 2.08 s vs 1 ms). Go's net/http has the same trap. Asking for IPv4 directly avoids it.
        if (uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns)
        {
            uri = new UriBuilder(uri) { Host = "127.0.0.1" }.Uri;
        }

        var text = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new Uri(uri.AbsolutePath is "" or "/" ? text + "/v1/" : text + "/");
    }

    /// <summary>Accepts the resource URL with or without the <c>/openai/v1</c> path.</summary>
    public static Uri FoundryEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The Azure AI Foundry endpoint must be an https URL such as https://<resource>.services.ai.azure.com/openai/v1.");
        }

        var text = uri.ToString().TrimEnd('/');
        return new Uri(text.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase) ? text + "/" : text + "/openai/v1/");
    }
}

/// <summary>A provider failure in a form the UI can explain: what happened, how to fix it, when to retry.</summary>
public sealed record AiFailure(Core.Tracker.CaptureError Kind, string Message, int? RetryAfterSeconds)
{
    /// <summary>
    /// Classifies an exception from any provider SDK. Status codes are read from the Anthropic and OpenAI exception
    /// types and from <see cref="HttpRequestException"/>, looking through inner exceptions.
    /// </summary>
    public static AiFailure From(Exception ex, bool timedOut, AiProvider? provider = null)
    {
        if (timedOut)
        {
            var seconds = (int)AiProviders.Timeout(provider ?? AiProvider.Claude).TotalSeconds;
            return new(Core.Tracker.CaptureError.Timeout, $"No answer within {seconds} s", null);
        }

        var status = StatusOf(ex);
        if (provider == AiProvider.Local)
        {
            // Same kinds as the cloud providers, but the fix is on this machine: start the server, pull the model.
            switch (status)
            {
                case 404:
                    return new(Core.Tracker.CaptureError.Provider, "404 Model not found — pull or load it first (e.g. ollama pull qwen3:8b)", null);
                case 401 or 403:
                    return new(Core.Tracker.CaptureError.Unauthorized, $"{status} {(status == 401 ? "Unauthorized" : "Forbidden")} — check the API key (optional for local servers)", null);
                case null when IsNetwork(ex):
                    return new(Core.Tracker.CaptureError.Network, "Could not reach the local server — is Ollama / LM Studio running at the endpoint?", null);
            }
        }

        return status switch
        {
            429 => new(Core.Tracker.CaptureError.RateLimited, "429 Too Many Requests", RetryAfter(ex)),
            401 or 403 => new(Core.Tracker.CaptureError.Unauthorized, $"{status} {(status == 401 ? "Unauthorized" : "Forbidden")} — check the API key in Settings", null),
            { } code => new(Core.Tracker.CaptureError.Provider, $"{code} {Reason(code)}", null),
            null when IsNetwork(ex) => new(Core.Tracker.CaptureError.Network, "Network error — the provider could not be reached", null),
            null => new(Core.Tracker.CaptureError.Provider, Shorten(ex.Message), null),
        };
    }

    public static int? StatusOf(Exception? ex) => ex switch
    {
        null => null,
        AnthropicApiException a => (int)a.StatusCode,
        ClientResultException { Status: > 0 } c => c.Status,
        HttpRequestException { StatusCode: { } code } => (int)code,
        _ => StatusOf(ex.InnerException),
    };

    private static int? RetryAfter(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is ClientResultException c && c.GetRawResponse() is { } response
                && response.Headers.TryGetValue("retry-after", out var value) && int.TryParse(value, out var seconds))
            {
                return seconds;
            }
        }

        return null;
    }

    private static bool IsNetwork(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is HttpRequestException or System.Net.Sockets.SocketException or AnthropicIOException)
            {
                return true;
            }
        }

        return false;
    }

    private static string Reason(int code) => code switch
    {
        400 => "Bad Request",
        404 => "Not Found — check the model ID",
        500 => "Internal Server Error",
        502 => "Bad Gateway",
        503 => "Service Unavailable",
        529 => "Overloaded",
        _ => "Error",
    };

    private static string Shorten(string message) => message.Length > 200 ? message[..200] + "…" : message;
}

/// <summary>Settings → "Test connection": one tiny request that must call a tool.</summary>
public sealed class ConnectionTester(IChatClientFactory factory)
{
    public async Task<ConnectionResult> TestAsync(AiProviderConfig config, CancellationToken ct = default)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var called = false;
            var ping = AIFunctionFactory.Create(() =>
            {
                called = true;
                return "pong";
            }, "ping", "Answers pong. Call it when asked to ping.");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(AiProviders.TestTimeout(config.Provider));
            using var client = factory.Create(config).AsBuilder().UseFunctionInvocation().Build();
            await client.GetResponseAsync(
                [new ChatMessage(ChatRole.User, "Call the ping tool once, then reply with the single word: ok.")],
                new ChatOptions { Tools = [ping], MaxOutputTokens = 64 },
                cts.Token);
            // Small local models often answer in text instead of calling the tool; say so, since captures need tools.
            var note = !called && config.Provider == AiProvider.Local ? "this model may not support tool calling" : null;
            return new ConnectionResult(true, called, (int)timer.ElapsedMilliseconds, null, note);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var timedOut = ex is OperationCanceledException;
            var failure = AiFailure.From(ex, timedOut, config.Provider);
            if (timedOut)
            {
                failure = failure with { Message = $"No answer within {(int)AiProviders.TestTimeout(config.Provider).TotalSeconds} s" };
            }

            return new ConnectionResult(false, false, (int)timer.ElapsedMilliseconds, failure.Message + Hint(failure, config.Provider));
        }
    }

    private static string Hint(AiFailure failure, AiProvider provider) => failure.Kind switch
    {
        // Local messages already say what to do.
        _ when provider == AiProvider.Local && failure.Kind is not Core.Tracker.CaptureError.Timeout => "",
        Core.Tracker.CaptureError.Timeout when provider == AiProvider.Local => " — the model may still be loading; try again",
        Core.Tracker.CaptureError.Provider when failure.Message.StartsWith("404", StringComparison.Ordinal) => "",
        Core.Tracker.CaptureError.Provider => " — check the model ID and endpoint",
        Core.Tracker.CaptureError.Network => " — check the endpoint and your connection",
        _ => "",
    };
}

/// <param name="Ok">The provider answered.</param>
/// <param name="ToolCalling">The model called the test tool.</param>
/// <param name="Milliseconds">Round trip.</param>
/// <param name="Error">What failed, with a fix hint.</param>
/// <param name="Note">A warning on success, e.g. that a local model did not call the tool.</param>
public sealed record ConnectionResult(bool Ok, bool ToolCalling, int Milliseconds, string? Error, string? Note = null);
