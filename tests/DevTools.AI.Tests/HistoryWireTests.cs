using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anthropic;
using Anthropic.Core;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;

namespace DevTools.AI.Tests;

/// <summary>
/// v1.11.0 fix: today's earlier actions are sent as real function calls and results. This sends the same history
/// through each provider's real client (Chat Completions — Local, Azure and OpenAI with Thinking off —, the OpenAI
/// Responses API, and Anthropic's Messages API) to a loopback server and checks each wire format pairs every call
/// with its result.
/// </summary>
public class HistoryWireTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly _today = new(2026, 12, 2);

    // One earlier capture that started an item, then the new message.
    private static (List<ChatMessage> Messages, ChatOptions Options, Guid ItemId) Request()
    {
        var todo = new Item { Id = Guid.NewGuid(), Title = "Write ADR", Day = _today, OriginDay = _today };
        var doing = todo.Clone();
        doing.Status = ItemStatus.Doing;
        var earlier = new CaptureMessage
        {
            Id = Guid.NewGuid(),
            Day = _today,
            Text = "start the ADR",
            State = CaptureState.Completed,
            ResponseText = "Started the ADR.",
            Actions = [new AppliedAction { FunctionName = TrackerFunctions.SetStatus, ItemId = todo.Id, State = ActionState.Applied, BeforeJson = ItemSnapshots.Write(todo), AfterJson = ItemSnapshots.Write(doing) }],
        };
        var current = new CaptureMessage { Id = Guid.NewGuid(), Day = _today, Text = "mark it done", State = CaptureState.Running };
        List<ChatMessage> messages = [new(ChatRole.System, "You are a tracker."), .. ConversationHistory.Build([earlier, current], current, _today), new(ChatRole.User, current.Text)];
        // The tools list only needs the schemas; the functions are never invoked here.
        var tools = new TrackerFunctions(current, null!, () => { }).Tools();
        return (messages, new ChatOptions { Tools = tools }, todo.Id);
    }

    [Fact]
    public async Task Chat_completions_sends_tool_calls_then_a_tool_message_with_the_same_id()
    {
        const string answer = """{"id":"x","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
        var (messages, options, itemId) = Request();

        var body = await RecordAsync(answer, async port =>
        {
            using var client = new ChatClientFactory().Create(new AiProviderConfig(AiProvider.Local, "qwen3:8b", "", $"http://127.0.0.1:{port}/v1"));
            return await client.GetResponseAsync(messages, options, Ct);
        });

        var sent = JsonDocument.Parse(body).RootElement.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "user"], sent.Select(m => m.GetProperty("role").GetString()));
        var call = sent[2].GetProperty("tool_calls")[0];
        Assert.Equal("history_0_0", call.GetProperty("id").GetString());
        Assert.Equal("set_status", call.GetProperty("function").GetProperty("name").GetString());
        var args = JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!).RootElement;
        Assert.Equal(itemId.ToString(), args.GetProperty("id").GetString());
        Assert.Equal("doing", args.GetProperty("status").GetString());
        Assert.Equal("history_0_0", sent[3].GetProperty("tool_call_id").GetString());
        Assert.Contains("todo → doing", sent[3].GetProperty("content").ToString(), StringComparison.Ordinal);
        Assert.Contains("Started the ADR.", sent[4].GetProperty("content").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Responses_api_sends_function_call_and_output_items_with_the_same_call_id()
    {
        const string answer = """
            {"id":"resp_1","object":"response","created_at":1,"status":"completed","model":"gpt-5.1",
             "output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant",
                        "content":[{"type":"output_text","text":"ok","annotations":[]}]}],
             "usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}
            """;
        var (messages, options, _) = Request();

        var body = await RecordAsync(answer, async port =>
        {
            using var client = ChatClientFactory.CreateOpenAI(new AiProviderConfig(AiProvider.OpenAI, "gpt-5.1", "sk-test", Thinking: true), new Uri($"http://127.0.0.1:{port}/v1/"));
            return await client.GetResponseAsync(messages, options, Ct);
        });

        var items = JsonDocument.Parse(body).RootElement.GetProperty("input").EnumerateArray().ToList();
        var call = Assert.Single(items, i => i.TryGetProperty("type", out var t) && t.GetString() == "function_call");
        var output = Assert.Single(items, i => i.TryGetProperty("type", out var t) && t.GetString() == "function_call_output");
        Assert.Equal("history_0_0", call.GetProperty("call_id").GetString());
        Assert.Equal("set_status", call.GetProperty("name").GetString());
        Assert.Equal("history_0_0", output.GetProperty("call_id").GetString());
        Assert.True(items.IndexOf(call) < items.IndexOf(output));
        // No item id on the replayed call: an "fc_…" id would make the API look for a stored reasoning item.
        Assert.False(call.TryGetProperty("id", out _), call.ToString());
    }

    [Fact]
    public async Task Anthropic_sends_tool_use_then_tool_result_with_the_same_id()
    {
        const string answer = """{"id":"msg_1","type":"message","role":"assistant","model":"claude-test","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""";
        var (messages, options, _) = Request();

        var body = await RecordAsync(answer, async port =>
        {
            using var client = new AnthropicClient(new ClientOptions { ApiKey = "test-key", MaxRetries = 0, BaseUrl = $"http://127.0.0.1:{port}" })
                .AsIChatClient("claude-test");
            return await client.GetResponseAsync(messages, options, Ct);
        });

        var sent = JsonDocument.Parse(body).RootElement.GetProperty("messages").EnumerateArray().ToList();
        var blocks = sent.SelectMany(m => m.GetProperty("content").ValueKind == JsonValueKind.Array
            ? m.GetProperty("content").EnumerateArray().Select(b => (Role: m.GetProperty("role").GetString(), Block: b))
            : []).ToList();
        var use = Assert.Single(blocks, b => b.Block.GetProperty("type").GetString() == "tool_use");
        var result = Assert.Single(blocks, b => b.Block.GetProperty("type").GetString() == "tool_result");
        Assert.Equal("assistant", use.Role);
        Assert.Equal("user", result.Role);
        Assert.Equal("history_0_0", use.Block.GetProperty("id").GetString());
        Assert.Equal("history_0_0", result.Block.GetProperty("tool_use_id").GetString());
        Assert.Equal("user", sent[^1].GetProperty("role").GetString());
    }

    // v1.12.0: a capture continued after its follow-up questions: the ask_user call (nested questions JSON) and its
    // result with the answers, last in the request, so the model continues from there.
    private static (List<ChatMessage> Messages, ChatOptions Options) Continuation()
    {
        var capture = new CaptureMessage { Id = Guid.NewGuid(), Day = _today, Text = "add a ticket for the payment retries bug", State = CaptureState.Running };
        FollowUps.Ask(capture, [new FollowUpQuestion("Which project?", [new("PAY", "Payments"), new("PLAT")])]);
        FollowUps.Answer(capture, [new FollowUpAnswer(Option: 0)]);
        List<ChatMessage> messages = [new(ChatRole.System, "You are a tracker."), .. ConversationHistory.Exchange(capture, 0)];
        return (messages, new ChatOptions { Tools = new TrackerFunctions(capture, null!, () => { }).Tools() });
    }

    [Fact]
    public async Task Chat_completions_sends_the_ask_user_call_with_nested_questions_and_the_answers_as_its_result()
    {
        const string answer = """{"id":"x","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
        var (messages, options) = Continuation();

        var body = await RecordAsync(answer, async port =>
        {
            using var client = new ChatClientFactory().Create(new AiProviderConfig(AiProvider.Local, "qwen3:8b", "", $"http://127.0.0.1:{port}/v1"));
            return await client.GetResponseAsync(messages, options, Ct);
        });

        var root = JsonDocument.Parse(body).RootElement;
        var sent = root.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["system", "user", "assistant", "tool"], sent.Select(m => m.GetProperty("role").GetString()));
        var call = sent[2].GetProperty("tool_calls")[0];
        Assert.Equal("ask_user", call.GetProperty("function").GetProperty("name").GetString());
        var args = JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!).RootElement;
        var question = args.GetProperty("questions")[0];
        Assert.Equal("Which project?", question.GetProperty("question").GetString());
        Assert.Equal("Payments", question.GetProperty("options")[0].GetProperty("detail").GetString());
        Assert.Contains("Which project? → PAY", sent[3].GetProperty("content").ToString(), StringComparison.Ordinal);

        // The hand-written schema reaches the provider as given (nested question objects).
        var tool = root.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("function").GetProperty("name").GetString() == "ask_user");
        Assert.Equal("array", tool.GetProperty("function").GetProperty("parameters").GetProperty("properties").GetProperty("questions").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Anthropic_sends_the_ask_user_tool_use_and_its_result()
    {
        const string answer = """{"id":"msg_1","type":"message","role":"assistant","model":"claude-test","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""";
        var (messages, options) = Continuation();

        var body = await RecordAsync(answer, async port =>
        {
            using var client = new AnthropicClient(new ClientOptions { ApiKey = "test-key", MaxRetries = 0, BaseUrl = $"http://127.0.0.1:{port}" })
                .AsIChatClient("claude-test");
            return await client.GetResponseAsync(messages, options, Ct);
        });

        var sent = JsonDocument.Parse(body).RootElement.GetProperty("messages").EnumerateArray().ToList();
        var blocks = sent.SelectMany(m => m.GetProperty("content").ValueKind == JsonValueKind.Array ? m.GetProperty("content").EnumerateArray() : []).ToList();
        var use = Assert.Single(blocks, b => b.GetProperty("type").GetString() == "tool_use");
        Assert.Equal("ask_user", use.GetProperty("name").GetString());
        Assert.Equal("PAY", use.GetProperty("input").GetProperty("questions")[0].GetProperty("options")[0].GetProperty("label").GetString());
        var result = Assert.Single(blocks, b => b.GetProperty("type").GetString() == "tool_result");
        Assert.Contains("Which project? → PAY", result.GetProperty("content").ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A one-shot loopback HTTP server: records the request body, answers <paramref name="answer"/>. (TcpListener, as
    /// in the other provider tests: HttpListener needs admin rights on Windows.)
    /// </summary>
    private static async Task<string> RecordAsync(string answer, Func<int, Task<ChatResponse>> send)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var served = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(Ct);
            var stream = socket.GetStream();
            var buffer = new byte[64 * 1024];
            var raw = new MemoryStream();
            while (true)
            {
                var n = await stream.ReadAsync(buffer, Ct);
                raw.Write(buffer, 0, n);
                var text = Encoding.UTF8.GetString(raw.ToArray());
                var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (split < 0)
                {
                    continue;
                }

                var headers = text[..split];
                var rest = text[(split + 4)..];
                var length = Regex.Match(headers, @"(?i)content-length:\s*(\d+)");
                if (length.Success && Encoding.UTF8.GetByteCount(rest) >= int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture))
                {
                    break;
                }

                if (Regex.IsMatch(headers, @"(?i)transfer-encoding:\s*chunked") && rest.EndsWith("0\r\n\r\n", StringComparison.Ordinal))
                {
                    break;
                }
            }

            var bytes = raw.ToArray();
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), Ct);
            var headEnd = bytes.AsSpan().IndexOf("\r\n\r\n"u8);
            var head = Encoding.ASCII.GetString(bytes, 0, headEnd);
            var body = bytes[(headEnd + 4)..];
            return Encoding.UTF8.GetString(Regex.IsMatch(head, @"(?i)transfer-encoding:\s*chunked") ? Unchunk(body) : body);
        }, Ct);

        var reply = await send(port);
        Assert.Equal("ok", reply.Text);
        return await served;
    }

    // Chunk sizes count bytes, so the body is decoded after joining the chunks.
    private static byte[] Unchunk(byte[] body)
    {
        var joined = new MemoryStream();
        var at = 0;
        while (true)
        {
            var line = at + body.AsSpan(at).IndexOf("\r\n"u8);
            var size = int.Parse(Encoding.ASCII.GetString(body, at, line - at), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (size == 0)
            {
                return joined.ToArray();
            }

            joined.Write(body, line + 2, size);
            at = line + 2 + size + 2;
        }
    }
}
