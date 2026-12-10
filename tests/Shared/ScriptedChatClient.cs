using System.Runtime.CompilerServices;
using DevTools.AI;
using Microsoft.Extensions.AI;

namespace DevTools.Tests.Shared;

/// <summary>
/// A fake model. Each round of a request (first call, then once per batch of function results) answers with the
/// next <see cref="Turn"/>: function calls, text, or an exception. No network, fully deterministic.
/// </summary>
public sealed class ScriptedChatClient(Func<IList<ChatMessage>, IReadOnlyList<ScriptedChatClient.Turn>> script) : IChatClient
{
    /// <summary>
    /// One model answer. <paramref name="Calls"/> are (function name, arguments) pairs. With a <paramref name="Gate"/>
    /// the streamed answer sends its text, then blocks until the gate opens or the request is cancelled (v1.11.0 stop).
    /// </summary>
    public sealed record Turn(IReadOnlyList<(string Name, Dictionary<string, object?> Args)>? Calls = null, string? Text = null, Exception? Throw = null, Gate? Gate = null);

    /// <summary>Where a held answer waits: <see cref="Reached"/> completes when it starts waiting; <see cref="Open"/> lets it finish.</summary>
    // DEV NOTE: two TaskCompletionSources used as one-shot signals, like two `chan struct{}` closed once in Go.
    public sealed class Gate
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        /// <summary>Set when the wait ended because the request was cancelled.</summary>
        public bool Cancelled { get; private set; }

        public void Open() => _open.TrySetResult();

        internal async Task WaitAsync(CancellationToken ct)
        {
            _reached.TrySetResult();
            try
            {
                await _open.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }
    }

    /// <summary>Every request's messages, for assertions on the prompt.</summary>
    public List<IList<ChatMessage>> Requests { get; } = [];

    public static Turn Call(string name, Dictionary<string, object?> args) => new([(name, args)]);

    public static Turn Calls(params (string Name, Dictionary<string, object?> Args)[] calls) => new(calls);

    public static Turn Say(string text) => new(Text: text);

    public static Turn Fail(Exception ex) => new(Throw: ex);

    /// <summary>Streams <paramref name="text"/>, then waits at <paramref name="gate"/> (a reply still being written).</summary>
    public static Turn Hold(Gate gate, string? text = null) => new(Text: text, Gate: gate);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (round, turn) = Next(messages);
        if (turn.Gate is { } gate)
        {
            await gate.WaitAsync(cancellationToken);
        }

        return Answer(round, turn);
    }

    private (int Round, Turn Turn) Next(IEnumerable<ChatMessage> messages)
    {
        var list = messages.ToList();
        Requests.Add(list);
        var turns = script(list);
        // The round is how many answers the model already gave to the newest user message. Earlier assistant
        // messages are today's conversation history (v1.10.0), not rounds of this request.
        var lastUser = list.FindLastIndex(m => m.Role == ChatRole.User);
        var round = list.Skip(lastUser + 1).Count(m => m.Role == ChatRole.Assistant);
        return (round, round < turns.Count ? turns[round] : Say("Done."));
    }

    private static ChatResponse Answer(int round, Turn turn)
    {
        if (turn.Throw is { } ex)
        {
            throw ex;
        }

        var message = new ChatMessage(ChatRole.Assistant, []);
        if (turn.Calls is { } calls)
        {
            var i = 0;
            foreach (var (name, args) in calls)
            {
                message.Contents.Add(new FunctionCallContent($"call_{round}_{i++}", name, args));
            }
        }

        if (turn.Text is { } text)
        {
            message.Contents.Add(new TextContent(text));
        }

        return new ChatResponse(message);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (round, turn) = Next(messages);
        if (turn.Gate is { } gate)
        {
            // The text arrives first (the user sees it streaming), then the reply hangs until opened or stopped.
            if (turn.Text is { } partial)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, partial);
            }

            await gate.WaitAsync(cancellationToken);
            turn = turn with { Text = null };
        }

        foreach (var update in Answer(round, turn).ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>Hands out <see cref="ScriptedChatClient"/>s and remembers the configs it was asked for.</summary>
public sealed class ScriptedChatClientFactory(Func<IList<ChatMessage>, IReadOnlyList<ScriptedChatClient.Turn>> script) : IChatClientFactory
{
    /// <summary>The script for clients created from now on; tests swap it between captures.</summary>
    public Func<IList<ChatMessage>, IReadOnlyList<ScriptedChatClient.Turn>> Script { get; set; } = script;

    public ScriptedChatClientFactory(params ScriptedChatClient.Turn[] turns)
        : this(_ => turns)
    {
    }

    public List<AiProviderConfig> Configs { get; } = [];

    public ScriptedChatClient? Last { get; private set; }

    public IChatClient Create(AiProviderConfig config)
    {
        Configs.Add(config);
        return Last = new ScriptedChatClient(Script);
    }
}
