using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DevTools.Tests.Shared;
using Microsoft.Extensions.AI;

namespace DevTools.AI.Tests;

/// <summary>The OpenAI provider: the Thinking switch picks the Responses API (on) or Chat Completions (off).</summary>
public class OpenAiProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Thinking_is_on_by_default_and_can_be_turned_off()
    {
        var ai = new AiSettings(new MemorySettingsStore(), new MemorySecretStore());
        await ai.SetModelAsync(AiProvider.OpenAI, "gpt-5.1", Ct);
        await ai.SetKeyAsync(AiProvider.OpenAI, "sk-test", Ct);

        Assert.True((await ai.GetConfigAsync(AiProvider.OpenAI, Ct))!.Thinking);

        await ai.SetThinkingAsync(AiProvider.OpenAI, false, Ct);
        Assert.False((await ai.GetConfigAsync(AiProvider.OpenAI, Ct))!.Thinking);
    }

    [Theory]
    [InlineData(AiProvider.OpenAI, true)]
    [InlineData(AiProvider.Local, true)]
    [InlineData(AiProvider.Claude, false)]
    [InlineData(AiProvider.AzureFoundry, false)]
    public void Only_openai_and_local_have_the_switch(AiProvider provider, bool expected) =>
        Assert.Equal(expected, AiProviders.HasThinkingSwitch(provider));

    [Fact]
    public async Task Thinking_on_uses_the_responses_api()
    {
        const string answer = """
            {"id":"resp_1","object":"response","created_at":1,"status":"completed","model":"gpt-5.1",
             "output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant",
                        "content":[{"type":"output_text","text":"ok","annotations":[]}]}],
             "usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}
            """;
        var (request, reply) = await RoundTripAsync(thinking: true, answer);

        Assert.StartsWith("POST /v1/responses ", request.Line, StringComparison.Ordinal);
        Assert.DoesNotContain("reasoning_effort", request.Body);
        Assert.Equal("ok", reply.Text);
    }

    [Fact]
    public async Task Thinking_off_uses_chat_completions_without_reasoning()
    {
        const string answer = """{"id":"x","object":"chat.completion","created":1,"model":"gpt-5.1","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
        var (request, reply) = await RoundTripAsync(thinking: false, answer);

        Assert.StartsWith("POST /v1/chat/completions ", request.Line, StringComparison.Ordinal);
        Assert.Contains("\"reasoning_effort\":\"none\"", request.Body);
        Assert.Equal("ok", reply.Text);
    }

    private sealed record Recorded(string Line, string Body);

    /// <summary>
    /// Sends "hi" through the real OpenAI client to a one-shot loopback server that records the request line and body
    /// and answers with <paramref name="answer"/>. (TcpListener: HttpListener needs admin rights on Windows.)
    /// </summary>
    private static async Task<(Recorded Request, ChatResponse Reply)> RoundTripAsync(bool thinking, string answer)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var served = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(Ct);
            var stream = socket.GetStream();
            var buffer = new byte[64 * 1024];
            var text = "";
            while (true)
            {
                var n = await stream.ReadAsync(buffer, Ct);
                text += Encoding.UTF8.GetString(buffer, 0, n);
                var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                var length = Regex.Match(text, @"(?i)content-length:\s*(\d+)");
                if (split >= 0 && length.Success && Encoding.UTF8.GetByteCount(text[(split + 4)..]) >= int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture))
                {
                    break;
                }
            }

            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), Ct);
            return new Recorded(text[..text.IndexOf("\r\n", StringComparison.Ordinal)], text[(text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
        }, Ct);

        using var client = ChatClientFactory.CreateOpenAI(
            new AiProviderConfig(AiProvider.OpenAI, "gpt-5.1", "sk-test", Thinking: thinking),
            new Uri($"http://127.0.0.1:{port}/v1/"));
        var reply = await client.GetResponseAsync("hi", cancellationToken: Ct);
        return (await served, reply);
    }
}
