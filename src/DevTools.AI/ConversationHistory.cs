using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;

namespace DevTools.AI;

/// <summary>
/// Today's conversation for the model (v1.10.0): the earlier captures of the same day, oldest first, so "make the
/// review P1" can refer to an item created a few messages ago.
/// </summary>
/// <remarks>
/// <para>
/// Each earlier capture becomes the same shape the function-calling loop itself sends within one request: the user
/// message, an assistant message with the function calls (<see cref="FunctionCallContent"/>), a tool message with
/// their results (<see cref="FunctionResultContent"/>), then the assistant's answer. The result text carries the
/// final outcome, including what the user did afterwards ("todo → doing (undone by the user)", "(user kept it)").
/// v1.11.0 fix: v1.10.0 summarised actions as text lines inside the assistant message, and small local models
/// (qwen3:8b) started imitating those lines in plain text instead of calling the functions, so nothing changed.
/// </para>
/// <para>
/// "Plan my day" offers only the read-only functions, so a planning request keeps the text summary
/// (<see cref="Summary"/>): no request carries calls to functions it does not offer. Failed captures are left out;
/// stopped ones count, answered "(stopped by the user)". v1.12.0: a capture still waiting for answers to its follow-up
/// questions is left out too; answered (or cancelled) questions replay as an <c>ask_user</c> call and its result. Only the newest captures that fit in
/// <see cref="MaxCharacters"/> (at most <see cref="MaxCaptures"/>) are sent; the open-items list in the system prompt
/// keeps the model right about the current state when older ones are dropped.
/// </para>
/// </remarks>
// DEV NOTE: a static class of pure functions — no services, no clock, no I/O — so it is tested with plain objects,
// like a Go package-level func that takes everything it needs as arguments.
public static partial class ConversationHistory
{
    public const int MaxCharacters = 12_000;
    public const int MaxCaptures = 30;

    /// <summary>The user message of a "Plan my day" capture (the worker sends the same text).</summary>
    public const string PlanText = "Plan my day.";

    /// <summary>What the history says for a reply the user stopped (v1.11.0).</summary>
    public const string StoppedLine = "(stopped by the user)";

    /// <summary>Call ids of replayed calls: <c>history_{capture}_{action}</c>, unique within one request.</summary>
    public const string CallIdPrefix = "history_";

    /// <summary>
    /// The messages to put between the system prompt and <paramref name="current"/>'s user message.
    /// </summary>
    /// <param name="dayCaptures">The captures stored for <paramref name="today"/>, oldest first (the store's order).</param>
    /// <param name="current">The capture being processed; it and anything after it (a Retry of an older one) are left out.</param>
    /// <param name="today">The tracker's day. Captures of another day never count, so after midnight the conversation starts empty.</param>
    public static List<ChatMessage> Build(IReadOnlyList<CaptureMessage> dayCaptures, CaptureMessage current, DateOnly today)
    {
        if (current.Day != today)
        {
            return [];
        }

        // Earlier = before the current capture in the day's order. A retried capture keeps its place, so only what
        // came before it is context; a new capture is not in the list yet (or is last), so everything else counts.
        var position = -1;
        for (var i = 0; i < dayCaptures.Count; i++)
        {
            if (dayCaptures[i].Id == current.Id)
            {
                position = i;
                break;
            }
        }

        var earlier = (position >= 0 ? dayCaptures.Take(position) : dayCaptures)
            .Where(c => c.Day == today && c.State is CaptureState.Completed or CaptureState.Stopped)
            .ToList();
        var asText = current.Source == CaptureSource.Plan;

        // Walk back from the newest and keep what fits; stop at the first one that does not, so the kept messages
        // are always a contiguous, most-recent stretch of the conversation. The size is measured on the messages
        // actually sent (texts, call names and arguments, results).
        var kept = new List<List<ChatMessage>>();
        var used = 0;
        for (var i = earlier.Count - 1; i >= 0 && kept.Count < MaxCaptures; i--)
        {
            var turn = Turn(earlier[i], i, asText);
            var size = turn.Sum(Size);
            if (used + size > MaxCharacters)
            {
                break;
            }

            used += size;
            kept.Add(turn);
        }

        kept.Reverse();
        return [.. kept.SelectMany(t => t)];
    }

    /// <summary>
    /// One earlier capture as messages. <paramref name="number"/> is its place in the day, so call ids stay unique
    /// and do not change when older captures drop out of the budget.
    /// </summary>
    public static List<ChatMessage> Turn(CaptureMessage capture, int number, bool asText = false)
    {
        if (asText)
        {
            return [new(ChatRole.User, UserText(capture)), new(ChatRole.Assistant, Summary(capture))];
        }

        var messages = Exchange(capture, number);

        // Always end with an assistant text, so the next user message follows an answer (some APIs reject a tool
        // result followed directly by a user message, or two user turns in a row).
        var answer = capture.State == CaptureState.Stopped
            ? StoppedLine
            : Answer(capture.ResponseText) is { Length: > 0 } text ? text : (capture.Actions.Count > 0 ? "Done." : "(no changes)");
        messages.Add(new ChatMessage(ChatRole.Assistant, answer));
        return messages;
    }

    /// <summary>
    /// A capture's user message and its calls with their results, without the final answer. v1.12.0: the worker sends
    /// this for the capture it continues after the user answered follow-up questions, so the model picks up right
    /// after its <c>ask_user</c> call, whose result holds the answers.
    /// </summary>
    /// <remarks>
    /// Each <c>ask_user</c> round closes a batch: the actions applied before it, then the question call, in one
    /// assistant message; then their results (the answers last) in one tool message. Actions after the last round form
    /// a final batch. Questions and answers are replayed as a real call and result, never as text, for the same reason
    /// as the actions: small models imitate text lines instead of calling the function.
    /// </remarks>
    public static List<ChatMessage> Exchange(CaptureMessage capture, int number)
    {
        var messages = new List<ChatMessage> { new(ChatRole.User, UserText(capture)) };
        var actions = capture.Actions;
        var rounds = FollowUps.Rounds(capture);
        var start = 0;
        for (var r = 0; r <= rounds.Count; r++)
        {
            var round = r < rounds.Count ? rounds[r] : null;
            var end = round is null ? actions.Count : Math.Clamp(round.ActionsBefore, start, actions.Count);

            // DEV NOTE: one assistant message holding every call, then one tool message holding every result — the
            // shape FunctionInvokingChatClient builds for parallel calls. Each provider client (Anthropic, OpenAI
            // Chat Completions and Responses, Azure, Ollama) turns it into its own wire format: tool_use/tool_result
            // blocks, tool_calls + role "tool", function_call/function_call_output items. Calls and results are
            // matched by CallId, like a request id echoed in a response.
            var calls = new List<AIContent>();
            var results = new List<AIContent>();
            for (var i = start; i < end; i++)
            {
                var id = $"{CallIdPrefix}{number}_{i}";
                calls.Add(new FunctionCallContent(id, actions[i].FunctionName, Arguments(actions[i])));
                results.Add(new FunctionResultContent(id, Outcome(actions[i])));
            }

            if (round is not null)
            {
                var id = $"{CallIdPrefix}{number}_q{r}";
                calls.Add(new FunctionCallContent(id, TrackerFunctions.AskUser, new Dictionary<string, object?> { ["questions"] = QuestionsArgument(round) }));
                results.Add(new FunctionResultContent(id, FollowUps.ResultText(round)));
            }

            if (calls.Count > 0)
            {
                messages.Add(new ChatMessage(ChatRole.Assistant, calls));
                messages.Add(new ChatMessage(ChatRole.Tool, results));
            }

            start = end;
        }

        return messages;
    }

    /// <summary>ask_user's <c>questions</c> argument as the model sent it: [{question, options: [{label, detail?}]}].</summary>
    // DEV NOTE: a JsonElement (not nested .NET objects), so every provider client writes it as plain JSON whatever
    // serializer settings it uses — like passing json.RawMessage in Go.
    public static JsonElement QuestionsArgument(FollowUpRound round) => JsonSerializer.SerializeToElement(
        round.Questions.Select(q => new
        {
            question = q.Question,
            options = q.Options.Select(o => o.Detail is null ? (object)new { label = o.Label } : new { label = o.Label, detail = o.Detail }),
        }));

    /// <summary>
    /// The arguments of a replayed call. The original JSON is not stored, so they are rebuilt from the snapshots:
    /// enough for the call to read naturally (the item id, and the fields the call set).
    /// </summary>
    public static Dictionary<string, object?> Arguments(AppliedAction action)
    {
        var before = ItemSnapshots.Read(action.BeforeJson);
        var after = ItemSnapshots.Read(action.AfterJson);
        var args = new Dictionary<string, object?>();
        if (action.FunctionName != TrackerFunctions.CreateItem && action.ItemId is { } id)
        {
            args["id"] = id.ToString();
        }

        var item = after ?? before;
        if (item is null)
        {
            return args;
        }

        switch (action.FunctionName)
        {
            case TrackerFunctions.CreateItem:
                args["kind"] = Lower(item.Kind);
                args["title"] = item.Title;
                args["status"] = Lower(item.Status);
                if (item.TicketKey is { } key)
                {
                    args["ticketKey"] = key;
                }

                if (item.Priority is { } p)
                {
                    args["priority"] = p;
                }

                break;
            case TrackerFunctions.SetStatus:
                args["status"] = Lower(item.Status);
                if (item.Status == ItemStatus.Blocked && item.BlockedNote is { } note)
                {
                    args["note"] = note;
                }

                break;
            case TrackerFunctions.Reschedule:
                args["day"] = Day(item.Day);
                break;
            case TrackerFunctions.LinkTicket when item.TicketKey is { } ticket:
                args["key"] = ticket;
                break;
            case TrackerFunctions.UpdateItem when before is not null && after is not null:
                if (before.Title != after.Title)
                {
                    args["title"] = after.Title;
                }

                if (before.Priority != after.Priority)
                {
                    args["priority"] = after.Priority ?? 0;
                }

                if (before.Kind != after.Kind)
                {
                    args["kind"] = Lower(after.Kind);
                }

                break;
        }

        return args;
    }

    /// <summary>
    /// The result the model sees for a replayed call: the final outcome in the history's wording, e.g.
    /// <c>PAY-1423 "Fix flaky checkout E2E test": todo → doing (undone by the user)</c>.
    /// </summary>
    public static string Outcome(AppliedAction action)
    {
        var line = ActionLine(action);
        // ActionLine starts with the function name, which the call already carries.
        return line.StartsWith(action.FunctionName, StringComparison.Ordinal)
            ? line[action.FunctionName.Length..].TrimStart(' ', ':')
            : line;
    }

    // Characters a message adds to the request: texts, call names with their arguments, result texts.
    private static int Size(ChatMessage message) => message.Contents.Sum(c => c switch
    {
        TextContent t => t.Text.Length,
        FunctionCallContent f => f.Name.Length + (f.Arguments?.Sum(a => a.Key.Length + (a.Value is JsonElement e ? e.GetRawText().Length : a.Value?.ToString()?.Length ?? 0)) ?? 0),
        FunctionResultContent r => r.Result?.ToString()?.Length ?? 0,
        _ => 0,
    });

    /// <summary>
    /// A stored answer as it goes back to the model, without lines that imitate an action ("set_status "X": todo →
    /// doing"). Answers saved while v1.10.0 sent actions as text can hold such lines, written by a model that called
    /// nothing; sent back, they teach the model to keep writing them instead of calling functions. Empty when nothing
    /// is left.
    /// </summary>
    public static string Answer(string? responseText) =>
        string.Join('\n', (responseText ?? "").Split('\n').Where(line => !ActionLike().IsMatch(line))).Trim();

    // DEV NOTE: [GeneratedRegex] writes the matcher at compile time (a source generator, like `go generate`), so the
    // class must be partial. It matches a line that starts — after spaces, a bullet or a backtick — with one of the
    // function names, then a space, quote, colon or parenthesis.
    [GeneratedRegex(@"^\s*(?:[-*•]\s*)?`?(?:create_item|update_item|set_status|reschedule|link_ticket|delete_item|list_items|plan_day|ask_user)\b`?\s*[\s""(:]")]
    private static partial Regex ActionLike();

    /// <summary>What the user sent: the capture's text, or <see cref="PlanText"/> for "Plan my day".</summary>
    public static string UserText(CaptureMessage capture) =>
        capture.Source == CaptureSource.Plan ? PlanText : capture.Text;

    /// <summary>
    /// The assistant's side of a finished capture as plain text (used for "Plan my day" requests): its answer, then one line per action. A stopped capture says
    /// <see cref="StoppedLine"/> instead of its half-written answer, then its actions in their final state (a roll
    /// back shows as "undone by the user" on each).
    /// </summary>
    public static string Summary(CaptureMessage capture)
    {
        var text = new StringBuilder();
        if (capture.State == CaptureState.Stopped)
        {
            text.AppendLine(StoppedLine);
        }
        else if (Answer(capture.ResponseText) is { Length: > 0 } answer)
        {
            text.AppendLine(answer);
        }

        foreach (var action in capture.Actions)
        {
            text.AppendLine(ActionLine(action));
        }

        // v1.12.0: the questions it asked and what the user answered.
        foreach (var round in FollowUps.Rounds(capture))
        {
            for (var i = 0; i < round.Questions.Count; i++)
            {
                var answer = round.Answers is { } a && i < a.Count ? FollowUps.Describe(round.Questions[i], a[i]) : "(not answered)";
                text.AppendLine($"Asked: {round.Questions[i].Question} → {answer}");
            }
        }

        return text.Length == 0 ? "(no changes)" : text.ToString().TrimEnd();
    }

    /// <summary>
    /// One action as a line: <c>set_status PAY-1423 "Fix flaky checkout E2E test": to-do → doing</c>, plus
    /// <c>(undone by the user)</c>, <c>(waiting for confirmation)</c> or <c>(user kept it)</c>.
    /// </summary>
    public static string ActionLine(AppliedAction action)
    {
        var before = ItemSnapshots.Read(action.BeforeJson);
        var after = ItemSnapshots.Read(action.AfterJson);
        var item = after ?? before;
        var name = item is null ? "" : " " + Label(item);

        var line = action.State switch
        {
            ActionState.Rejected => $"{action.FunctionName}{name}: not applied — {action.Detail}",
            ActionState.NeedsConfirmation => $"{action.FunctionName}{name} (waiting for confirmation)",
            ActionState.Declined => $"{action.FunctionName}{name} (user kept it)",
            _ => $"{action.FunctionName}{name}{Change(action, before, after)}",
        };

        return action is { State: ActionState.Applied, UndoneUtc: not null } ? line + " (undone by the user)" : line;
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private static string Label(Item item) =>
        item.TicketKey is { } key ? $"{key} \"{item.Title}\"" : $"\"{item.Title}\"";

    private static string Change(AppliedAction action, Item? before, Item? after)
    {
        if (after is null)
        {
            return "";
        }

        if (action.FunctionName == TrackerFunctions.DeleteItem)
        {
            return ": deleted";
        }

        if (before is null)
        {
            // create_item (or a plain task made without AI).
            var parts = new List<string> { Lower(after.Kind), Lower(after.Status) };
            if (after.Priority is { } p)
            {
                parts.Add($"P{p}");
            }

            if (after.DueUtc is not null)
            {
                parts.Add("with a due time");
            }

            if (after.BlockedNote is { } note)
            {
                parts.Add($"blocked: {note}");
            }

            return $": created ({string.Join(", ", parts)})";
        }

        var changes = new List<string>();
        if (before.Status != after.Status)
        {
            changes.Add($"{Lower(before.Status)} → {Lower(after.Status)}" + (after.BlockedNote is { } n && after.Status == ItemStatus.Blocked ? $" ({n})" : ""));
        }

        if (before.Title != after.Title)
        {
            changes.Add($"title \"{before.Title}\" → \"{after.Title}\"");
        }

        if (before.Priority != after.Priority)
        {
            changes.Add($"priority {Priority(before.Priority)} → {Priority(after.Priority)}");
        }

        if (before.Kind != after.Kind)
        {
            changes.Add($"kind {Lower(before.Kind)} → {Lower(after.Kind)}");
        }

        if (before.Day != after.Day)
        {
            changes.Add($"day {Day(before.Day)} → {Day(after.Day)}");
        }

        if (before.DueUtc != after.DueUtc)
        {
            changes.Add(after.DueUtc is null ? "due time cleared" : "due time changed");
        }

        if (before.TicketKey != after.TicketKey)
        {
            changes.Add($"ticket {after.TicketKey ?? "removed"}");
        }

        if (!before.Tags.SequenceEqual(after.Tags))
        {
            changes.Add(after.Tags.Count == 0 ? "tags cleared" : "tags " + string.Join(" ", after.Tags.Select(t => "#" + t)));
        }

        if (before.Details != after.Details)
        {
            changes.Add("details changed");
        }

        return changes.Count == 0 ? "" : ": " + string.Join("; ", changes);
    }

    private static string Lower<T>(T value)
        where T : struct, Enum =>
        value.ToString().ToLowerInvariant();

    private static string Priority(int? priority) => priority is { } p ? $"P{p}" : "none";

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
