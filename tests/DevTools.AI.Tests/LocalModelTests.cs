using System.Net;
using System.Text;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using Microsoft.Extensions.AI;

namespace DevTools.AI.Tests;

/// <summary>The "Local model" provider: endpoint rules, readiness without a key, the model list and error wording.</summary>
public class LocalModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434/v1/")]
    [InlineData("http://127.0.0.1:11434/", "http://127.0.0.1:11434/v1/")]
    [InlineData("http://127.0.0.1:11434/v1", "http://127.0.0.1:11434/v1/")]
    [InlineData("  http://127.0.0.1:1234/v1/  ", "http://127.0.0.1:1234/v1/")]
    // "localhost" becomes IPv4: Windows tries ::1 first, which local servers do not listen on (~2 s per connect).
    [InlineData("http://localhost:11434", "http://127.0.0.1:11434/v1/")]
    [InlineData("http://LOCALHOST:1234/v1", "http://127.0.0.1:1234/v1/")]
    [InlineData("http://[::1]:11434/v1", "http://[::1]:11434/v1/")]
    [InlineData("https://gpu-box.lan/llm/v1", "https://gpu-box.lan/llm/v1/")]
    [InlineData("http://host.docker.internal:11434/v1?x=1", "http://host.docker.internal:11434/v1/")]
    public void Endpoint_is_normalised(string typed, string expected) =>
        Assert.Equal(expected, ChatClientFactory.LocalEndpoint(typed).ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("localhost:11434")]
    [InlineData("ftp://localhost/v1")]
    [InlineData("not a url")]
    public void Endpoint_rejects_anything_but_http(string? typed) =>
        Assert.Throws<ArgumentException>(() => ChatClientFactory.LocalEndpoint(typed));

    [Fact]
    public async Task Local_is_ready_with_endpoint_and_model_and_no_key()
    {
        var settings = new MemorySettingsStore();
        var ai = new AiSettings(settings, new MemorySecretStore());

        Assert.Null(await ai.GetConfigAsync(AiProvider.Local, Ct));

        await ai.SetEndpointAsync(AiProvider.Local, "http://localhost:11434/v1", Ct);
        await ai.SetModelAsync(AiProvider.Local, "qwen3:8b", Ct);
        await ai.SetDefaultAsync(AiProvider.Local, Ct);

        var config = await ai.GetConfigAsync(AiProvider.Local, Ct);
        Assert.NotNull(config);
        Assert.Equal("", config.ApiKey);
        Assert.Equal("qwen3:8b", (await ai.GetActiveAsync(Ct))?.Model);
        Assert.True(config.Thinking); // on unless turned off

        await ai.SetThinkingAsync(AiProvider.Local, false, Ct);
        Assert.False((await ai.GetConfigAsync(AiProvider.Local, Ct))!.Thinking);

        // The cloud providers still need a key.
        await ai.SetModelAsync(AiProvider.OpenAI, "gpt-5.1", Ct);
        Assert.Null(await ai.GetConfigAsync(AiProvider.OpenAI, Ct));
    }

    [Fact]
    public async Task A_ready_provider_is_used_when_the_saved_default_has_no_key()
    {
        // Only a local model set up, "Make default" never clicked: the default is still Claude, which has no key.
        var settings = new MemorySettingsStore();
        var secrets = new MemorySecretStore();
        var ai = new AiSettings(settings, secrets);
        Assert.Null(await ai.GetActiveAsync(Ct));

        await ai.SetEndpointAsync(AiProvider.Local, "http://127.0.0.1:11434/v1", Ct);
        await ai.SetModelAsync(AiProvider.Local, "qwen3:8b", Ct);

        Assert.Equal(AiProvider.Local, (await ai.GetActiveAsync(Ct))?.Provider);
        Assert.Single(await ai.GetAllAsync(Ct), p => p.IsDefault); // the badge moves with it

        // Once the saved default is ready again it wins.
        await ai.SetModelAsync(AiProvider.Claude, "claude-sonnet-5-5", Ct);
        await ai.SetKeyAsync(AiProvider.Claude, "sk-ant-test", Ct);
        Assert.Equal(AiProvider.Claude, (await ai.GetActiveAsync(Ct))?.Provider);
    }

    [Fact]
    public void Local_is_appended_so_saved_defaults_keep_their_meaning()
    {
        // ai.defaultProvider is stored as the enum's number: existing members must keep theirs.
        Assert.Equal(0, (int)AiProvider.Claude);
        Assert.Equal(1, (int)AiProvider.OpenAI);
        Assert.Equal(2, (int)AiProvider.AzureFoundry);
        Assert.Equal(3, (int)AiProvider.Local);
    }

    [Fact]
    public async Task Model_list_reads_the_openai_format_from_ollama()
    {
        var server = new FakeServer(HttpStatusCode.OK, """
            {"object":"list","data":[{"id":"qwen3:8b","object":"model","owned_by":"library"},{"id":"llama3.1:8b","object":"model"},{"id":"Gemma3:4b"}]}
            """);

        var models = await new ModelCatalog(server).ListAsync(AiProvider.Local, "http://localhost:11434", null, Ct);

        Assert.Equal(["Gemma3:4b", "llama3.1:8b", "qwen3:8b"], models);
        Assert.Equal("http://127.0.0.1:11434/v1/models", server.LastRequest!.RequestUri!.ToString());
        Assert.Null(server.LastRequest.Headers.Authorization);
    }

    [Fact]
    public async Task Model_list_from_lm_studio_sends_the_optional_key()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"data":[{"id":"qwen/qwen3-8b","object":"model","owned_by":"organization_owner"}],"object":"list"}""");

        var models = await new ModelCatalog(server).ListAsync(AiProvider.Local, "http://localhost:1234/v1", "lm-key", Ct);

        Assert.Equal(["qwen/qwen3-8b"], models);
        Assert.Equal("Bearer lm-key", server.LastRequest!.Headers.Authorization!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}", "404")]
    [InlineData(HttpStatusCode.OK, "{\"models\":[]}", "not in the expected format")]
    [InlineData(HttpStatusCode.OK, "<html>", "not JSON")]
    public async Task Model_list_failures_are_readable(HttpStatusCode status, string body, string expected)
    {
        var ex = await Assert.ThrowsAsync<ModelCatalogException>(() =>
            new ModelCatalog(new FakeServer(status, body)).ListAsync(AiProvider.Local, "http://localhost:11434/v1", null, Ct));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task Model_list_from_a_stopped_server_says_so()
    {
        var ex = await Assert.ThrowsAsync<ModelCatalogException>(() =>
            new ModelCatalog(new FakeServer(new HttpRequestException("Connection refused"))).ListAsync(AiProvider.Local, "http://localhost:11434/v1", null, Ct));

        Assert.Contains("is Ollama / LM Studio running", ex.Message);
    }

    [Fact]
    public void Failures_from_a_local_server_point_at_the_local_fix()
    {
        var refused = new HttpRequestException("Connection refused", new System.Net.Sockets.SocketException(10061));
        Assert.Equal(CaptureError.Network, AiFailure.From(refused, false, AiProvider.Local).Kind);
        Assert.Contains("is Ollama / LM Studio running", AiFailure.From(refused, false, AiProvider.Local).Message);
        Assert.DoesNotContain("Ollama", AiFailure.From(refused, false, AiProvider.OpenAI).Message);

        var missing = new HttpRequestException("Not Found", null, HttpStatusCode.NotFound);
        Assert.Contains("ollama pull", AiFailure.From(missing, false, AiProvider.Local).Message);

        Assert.Equal("No answer within 180 s", AiFailure.From(new OperationCanceledException(), true, AiProvider.Local).Message);
        Assert.Equal("No answer within 60 s", AiFailure.From(new OperationCanceledException(), true, AiProvider.Claude).Message);
    }

    [Fact]
    public async Task Test_connection_to_a_closed_port_reports_the_server_is_not_running()
    {
        // The real factory and OpenAI client, pointed at a port nothing listens on.
        var result = await new ConnectionTester(new ChatClientFactory())
            .TestAsync(new AiProviderConfig(AiProvider.Local, "qwen3:8b", "", "http://127.0.0.1:9/v1"), Ct);

        Assert.False(result.Ok);
        Assert.Contains("is Ollama / LM Studio running", result.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_thinking_switch_reaches_the_wire(bool thinking)
    {
        // A one-shot HTTP server on a free loopback port that records the request body and answers like Ollama.
        // (TcpListener rather than HttpListener: the latter needs admin rights for 127.0.0.1 on Windows.)
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var served = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(Ct);
            var stream = socket.GetStream();
            var buffer = new byte[64 * 1024];
            var text = "";
            // Read until the whole body (Content-Length) has arrived.
            while (true)
            {
                var n = await stream.ReadAsync(buffer, Ct);
                text += Encoding.UTF8.GetString(buffer, 0, n);
                var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                var length = System.Text.RegularExpressions.Regex.Match(text, @"(?i)content-length:\s*(\d+)");
                if (split >= 0 && length.Success && Encoding.UTF8.GetByteCount(text[(split + 4)..]) >= int.Parse(length.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                {
                    break;
                }
            }

            const string answer = """{"id":"x","object":"chat.completion","created":1,"model":"qwen3:8b","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), Ct);
            return text[(text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        }, Ct);

        using var client = new ChatClientFactory().Create(new AiProviderConfig(AiProvider.Local, "qwen3:8b", "", $"http://127.0.0.1:{port}/v1", thinking));
        var reply = await client.GetResponseAsync("hi", cancellationToken: Ct);

        Assert.Equal("ok", reply.Text);
        var body = await served;
        if (thinking)
        {
            Assert.DoesNotContain("reasoning_effort", body); // the model's own default
        }
        else
        {
            Assert.Contains("\"reasoning_effort\":\"none\"", body);
        }
    }

    [Fact]
    public async Task Claude_models_are_read_with_the_key_newest_first()
    {
        var server = new FakeServer(HttpStatusCode.OK, """
            {"data":[{"type":"model","id":"claude-opus-5-5","display_name":"Claude Opus 5.5"},{"type":"model","id":"claude-sonnet-5-5"},{"type":"model","id":"claude-haiku-5-5"}],"has_more":false}
            """);

        var models = await new ModelCatalog(server).ListAsync(AiProvider.Claude, null, "sk-ant-test", Ct);

        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"], models);
        Assert.Equal("https://api.anthropic.com/v1/models?limit=1000", server.LastRequest!.RequestUri!.ToString());
        Assert.Equal("sk-ant-test", server.LastRequest.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", server.LastRequest.Headers.GetValues("anthropic-version").Single());
    }

    [Fact]
    public async Task OpenAI_models_keep_chat_models_newest_first()
    {
        var server = new FakeServer(HttpStatusCode.OK, """
            {"object":"list","data":[
              {"id":"gpt-5.1-mini","created":1700000200},{"id":"text-embedding-3-small","created":1700000900},
              {"id":"gpt-5.1","created":1700000300},{"id":"whisper-1","created":1},{"id":"gpt-4o-mini-tts","created":2},
              {"id":"dall-e-3","created":3},{"id":"gpt-image-1","created":4},{"id":"gpt-4o-realtime-preview","created":5},
              {"id":"omni-moderation-latest","created":6},{"id":"o4-mini","created":1700000100}]}
            """);

        var models = await new ModelCatalog(server).ListAsync(AiProvider.OpenAI, null, "sk-test", Ct);

        Assert.Equal(["gpt-5.1", "gpt-5.1-mini", "o4-mini"], models);
        Assert.Equal("https://api.openai.com/v1/models", server.LastRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer sk-test", server.LastRequest.Headers.Authorization!.ToString());
    }

    [Theory]
    [InlineData(AiProvider.Claude)]
    [InlineData(AiProvider.OpenAI)]
    public async Task Cloud_model_list_with_a_refused_key_says_so(AiProvider provider)
    {
        var ex = await Assert.ThrowsAsync<ModelCatalogException>(() =>
            new ModelCatalog(new FakeServer(HttpStatusCode.Unauthorized, "{}")).ListAsync(provider, null, "bad", Ct));

        Assert.Contains("refused the API key (401)", ex.Message);
    }

    [Fact]
    public async Task Cloud_model_list_needs_a_key_and_azure_is_not_listed()
    {
        var server = new FakeServer(HttpStatusCode.OK, "{\"data\":[]}");

        var noKey = await Assert.ThrowsAsync<ModelCatalogException>(() => new ModelCatalog(server).ListAsync(AiProvider.Claude, null, null, Ct));
        Assert.Contains("Save a Claude API key", noKey.Message);

        Assert.False(ModelCatalog.CanList(AiProvider.AzureFoundry));
        await Assert.ThrowsAsync<ModelCatalogException>(() =>
            new ModelCatalog(server).ListAsync(AiProvider.AzureFoundry, "https://x.services.ai.azure.com", "key", Ct));
        Assert.Null(server.LastRequest);
    }

    /// <summary>An <see cref="IHttpClientFactory"/> whose clients get a fixed answer (or exception) and record the request.</summary>
    private sealed class FakeServer : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Func<HttpResponseMessage> _answer;

        public FakeServer(HttpStatusCode status, string body) =>
            _answer = () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        public FakeServer(Exception error) => _answer = () => throw error;

        public HttpRequestMessage? LastRequest { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_answer());
        }
    }
}
