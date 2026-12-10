using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DevTools.AI;

/// <summary>
/// Settings → AI providers → model list: asks the provider which models this key (or this local server) can use, so
/// the Model ID field only suggests models that exist.
/// <list type="bullet">
/// <item>Claude: <c>GET https://api.anthropic.com/v1/models</c> (<c>x-api-key</c>), newest first.</item>
/// <item>OpenAI: <c>GET https://api.openai.com/v1/models</c> (Bearer key), chat models only, newest first.</item>
/// <item>Local: the OpenAI-compatible <c>GET &lt;endpoint&gt;/models</c> that Ollama, LM Studio, llama.cpp and vLLM serve, A–Z.</item>
/// <item>Azure AI Foundry: not listed. Its key can only reach <c>/openai/v1/models</c>, which returns the base models the
/// resource could deploy, not the deployments the field needs; listing deployments takes an Azure (ARM) sign-in.</item>
/// </list>
/// </summary>
// DEV NOTE: IHttpClientFactory hands out HttpClients that share pooled connections, so creating one per call is
// cheap and safe — the .NET answer to "keep one http.Client for the whole program" in Go. A named client
// ("ai-models") gets its own settings, registered once in ServiceCollectionExtensions.
public sealed class ModelCatalog(IHttpClientFactory http)
{
    public const string HttpClientName = "ai-models";

    /// <summary>A server that answers at all answers this fast; a slower one is treated as down.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static readonly Uri AnthropicModels = new("https://api.anthropic.com/v1/models?limit=1000");
    public static readonly Uri OpenAIModels = new("https://api.openai.com/v1/models");

    /// <summary>True when the provider can list its models (every provider but Azure AI Foundry).</summary>
    public static bool CanList(AiProvider provider) => provider is AiProvider.Claude or AiProvider.OpenAI or AiProvider.Local;

    /// <summary>The model IDs the provider offers this key. Throws <see cref="ModelCatalogException"/> with a readable message.</summary>
    public Task<IReadOnlyList<string>> ListAsync(AiProvider provider, string? endpoint, string? apiKey, CancellationToken ct = default) =>
        provider switch
        {
            AiProvider.Claude => ListClaudeAsync(apiKey, ct),
            AiProvider.OpenAI => ListOpenAIAsync(apiKey, ct),
            AiProvider.Local => ListLocalAsync(endpoint, apiKey, ct),
            _ => throw new ModelCatalogException($"{AiProviders.Name(provider)} can't list its deployments with a key — type the deployment name."),
        };

    private async Task<IReadOnlyList<string>> ListClaudeAsync(string? apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AnthropicModels);
        request.Headers.Add("x-api-key", RequireKey(AiProvider.Claude, apiKey));
        request.Headers.Add("anthropic-version", "2023-06-01");

        // The API already sorts newest first, the order worth showing.
        return await SendAsync(AiProvider.Claude, request, data => [.. Ids(data).Distinct(StringComparer.Ordinal)], ct);
    }

    private async Task<IReadOnlyList<string>> ListOpenAIAsync(string? apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OpenAIModels);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RequireKey(AiProvider.OpenAI, apiKey));

        // The list has no order and mixes in embeddings, speech, images…: keep chat models, newest first.
        return await SendAsync(AiProvider.OpenAI, request, data => [.. data.EnumerateArray()
            .Select(m => (Id: m.TryGetProperty("id", out var id) ? id.GetString() : null,
                          Created: m.TryGetProperty("created", out var c) && c.TryGetInt64(out var t) ? t : 0))
            .Where(m => m.Id is { Length: > 0 } && IsOpenAIChatModel(m.Id))
            .OrderByDescending(m => m.Created)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .Select(m => m.Id!)
            .Distinct(StringComparer.Ordinal)], ct);
    }

    private async Task<IReadOnlyList<string>> ListLocalAsync(string? endpoint, string? apiKey, CancellationToken ct)
    {
        Uri baseUri;
        try
        {
            baseUri = ChatClientFactory.LocalEndpoint(endpoint);
        }
        catch (ArgumentException ex)
        {
            throw new ModelCatalogException(ex.Message, ex);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "models"));
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return await SendAsync(AiProvider.Local, request,
            data => [.. Ids(data).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)], ct);
    }

    /// <summary>
    /// OpenAI's list holds every model the key can reach. These families can't answer a chat request with tools,
    /// so they are left out; anything else (including families released later) stays.
    /// </summary>
    public static bool IsOpenAIChatModel(string id) =>
        !_notChat.Any(part => id.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] _notChat =
    [
        "embedding", "tts", "whisper", "transcribe", "audio", "realtime", "dall-e", "image", "sora", "moderation",
        "search", "computer-use", "davinci", "babbage", "instruct",
    ];

    private static string RequireKey(AiProvider provider, string? apiKey) =>
        string.IsNullOrWhiteSpace(apiKey) ? throw new ModelCatalogException($"Save a {AiProviders.Name(provider)} API key to list its models.") : apiKey;

    private static IEnumerable<string> Ids(JsonElement data) => data.EnumerateArray()
        .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
        .OfType<string>()
        .Where(id => id.Length > 0);

    private async Task<IReadOnlyList<string>> SendAsync(AiProvider provider, HttpRequestMessage request,
        Func<JsonElement, IReadOnlyList<string>> read, CancellationToken ct)
    {
        var local = provider == AiProvider.Local;
        var where = local ? request.RequestUri!.GetLeftPart(UriPartial.Path) : AiProviders.Name(provider);

        using var client = http.CreateClient(HttpClientName);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            using var response = await client.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new ModelCatalogException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && !local
                    ? $"{where} refused the API key ({(int)response.StatusCode}) — check it, or paste a new one."
                    : $"{where} answered {(int)response.StatusCode} {response.ReasonPhrase} for {request.RequestUri}.");
            }

            await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: cts.Token);
            if (!json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                throw new ModelCatalogException($"The model list from {where} is not in the expected format (no \"data\" array).");
            }

            return read(data);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ModelCatalogException(local
                ? $"No answer from {where} within {Timeout.TotalSeconds:0} s — is the server running?"
                : $"No answer from {where} within {Timeout.TotalSeconds:0} s — check your connection.");
        }
        catch (HttpRequestException ex)
        {
            throw new ModelCatalogException(local
                ? $"Could not reach {where} — is Ollama / LM Studio running?"
                : $"Could not reach {where} — check your connection.", ex);
        }
        catch (JsonException ex)
        {
            throw new ModelCatalogException(local
                ? "The server's answer is not JSON — is this an OpenAI-compatible endpoint?"
                : $"The answer from {where} is not JSON.", ex);
        }
    }
}

/// <summary>Why the model list could not be read, in words the Settings card can show as is.</summary>
public sealed class ModelCatalogException(string message, Exception? inner = null) : Exception(message, inner);
