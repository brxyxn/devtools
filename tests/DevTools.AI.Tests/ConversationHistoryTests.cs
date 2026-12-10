using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;

namespace DevTools.AI.Tests;

/// <summary>v1.10.0: today's conversation as user / assistant pairs, with the budget and the day boundary.</summary>
public class ConversationHistoryTests
{
    private static readonly DateOnly _today = new(2026, 12, 2);

    private static int _minute;

    private static CaptureMessage Capture(string text, CaptureState state = CaptureState.Completed, string? answer = null,
        CaptureSource source = CaptureSource.Typed, DateOnly? day = null, AppliedAction[]? actions = null) => new()
        {
            Id = Guid.NewGuid(),
            Day = day ?? _today,
            Source = source,
            Text = source == CaptureSource.Plan ? "Plan my day" : text,
            Provider = "Claude",
            CreatedUtc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc).AddMinutes(Interlocked.Increment(ref _minute)),
            State = state,
            ResponseText = answer,
            Actions = [.. actions ?? []],
        };

    private static Item Item(string title, ItemStatus status = ItemStatus.Todo, string? key = null, int? priority = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Status = status,
        TicketKey = key,
        Priority = priority,
        Day = _today,
        OriginDay = _today,
    };

    private static AppliedAction Action(string function, Item? before, Item? after, ActionState state = ActionState.Applied, DateTime? undone = null) => new()
    {
        FunctionName = function,
        ItemId = (after ?? before)?.Id,
        State = state,
        BeforeJson = ItemSnapshots.Write(before),
        AfterJson = ItemSnapshots.Write(after),
        UndoneUtc = undone,
    };

    private static string[] Texts(IEnumerable<ChatMessage> messages) => [.. messages.Select(Render).Select(t => t.ReplaceLineEndings("\n"))];

    // One line per message: text as is; calls as "call <id> name(key=value, …)"; results as "<id> → outcome".
    private static string Render(ChatMessage m) => $"{m.Role}: " + string.Join(" | ", m.Contents.Select(c => c switch
    {
        TextContent t => t.Text,
        FunctionCallContent f => $"call {f.CallId} {f.Name}({string.Join(", ", (f.Arguments ?? new Dictionary<string, object?>()).Select(a => $"{a.Key}={a.Value}"))})",
        FunctionResultContent r => $"{r.CallId} → {r.Result}",
        _ => c.GetType().Name,
    }));

    [Fact]
    public void Earlier_captures_become_calls_and_results_like_the_tool_loop_sends_them()
    {
        var review = Item("Review Ana's PR");
        var first = Capture("add a task to review Ana's PR", answer: "Added it.",
            actions: [Action(TrackerFunctions.CreateItem, null, review)]);
        var second = Capture("what is open?", answer: "Just the review.");
        var current = Capture("make the review P1", state: CaptureState.Running);

        var messages = ConversationHistory.Build([first, second, current], current, _today);

        Assert.Equal(
        [
            "user: add a task to review Ana's PR",
            "assistant: call history_0_0 create_item(kind=task, title=Review Ana's PR, status=todo)",
            "tool: history_0_0 → \"Review Ana's PR\": created (task, todo)",
            "assistant: Added it.",
            "user: what is open?",
            "assistant: Just the review.",
        ], Texts(messages));
        // The answer is plain text, never an action line the model could learn to imitate.
        Assert.DoesNotContain(messages, m => m.Role == ChatRole.Assistant && m.Text.Contains("create_item", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_call_has_one_result_with_the_same_unique_id()
    {
        var a = Item("A");
        var b = Item("B");
        var bDoing = b.Clone();
        bDoing.Status = ItemStatus.Doing;
        var first = Capture("two things", actions: [Action(TrackerFunctions.CreateItem, null, a), Action(TrackerFunctions.SetStatus, b, bDoing)]);
        var second = Capture("again", actions: [Action(TrackerFunctions.SetStatus, b, bDoing)]);
        var current = Capture("now", state: CaptureState.Running);

        var messages = ConversationHistory.Build([first, second, current], current, _today);

        var calls = messages.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).Select(c => c.CallId).ToList();
        var results = messages.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Select(r => r.CallId).ToList();
        Assert.Equal(["history_0_0", "history_0_1", "history_1_0"], calls);
        Assert.Equal(calls, results);
        Assert.All(messages.Where(m => m.Contents.OfType<FunctionResultContent>().Any()), m => Assert.Equal(ChatRole.Tool, m.Role));
        // A capture with actions but no answer still ends with an assistant text before the next user message.
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant],
            messages.Select(m => m.Role));
        Assert.Equal("Done.", messages[3].Text);
    }

    [Fact]
    public void Results_carry_undo_confirm_keep_and_rejection()
    {
        var notes = Item("Write notes");
        var notesP1 = notes.Clone();
        notesP1.Priority = 1;
        var spike = Item("Spike: gRPC streaming");
        var lunch = Item("Lunch reminder");
        var capture = Capture("lots", actions:
        [
            Action(TrackerFunctions.UpdateItem, notes, notesP1, undone: DateTime.UtcNow),
            Action(TrackerFunctions.DeleteItem, spike, null, ActionState.NeedsConfirmation),
            Action(TrackerFunctions.DeleteItem, lunch, null, ActionState.Declined),
            new AppliedAction { FunctionName = TrackerFunctions.CreateItem, State = ActionState.Rejected, Detail = "A title is required." },
        ]);
        var current = Capture("next", state: CaptureState.Running);

        var lines = Texts(ConversationHistory.Build([capture, current], current, _today));

        Assert.Equal(
        [
            "user: lots",
            $"assistant: call history_0_0 update_item(id={notes.Id}, priority=1) | call history_0_1 delete_item(id={spike.Id}) | call history_0_2 delete_item(id={lunch.Id}) | call history_0_3 create_item()",
            "tool: history_0_0 → \"Write notes\": priority none → P1 (undone by the user) | history_0_1 → \"Spike: gRPC streaming\" (waiting for confirmation) | history_0_2 → \"Lunch reminder\" (user kept it) | history_0_3 → not applied — A title is required.",
            "assistant: Done.",
        ], lines);
    }

    [Fact]
    public void A_plan_request_gets_the_text_summary_without_calls_to_functions_it_does_not_offer()
    {
        var todo = Item("Fix flaky checkout E2E test", key: "PAY-1423");
        var doing = todo.Clone();
        doing.Status = ItemStatus.Doing;
        var earlier = Capture("start PAY-1423", answer: "Started.", actions: [Action(TrackerFunctions.SetStatus, todo, doing)]);
        var plan = Capture("", state: CaptureState.Running, source: CaptureSource.Plan);

        var messages = ConversationHistory.Build([earlier, plan], plan, _today);

        Assert.Equal(["user: start PAY-1423", "assistant: Started.\nset_status PAY-1423 \"Fix flaky checkout E2E test\": todo → doing"], Texts(messages));
        Assert.DoesNotContain(messages, m => m.Contents.Any(c => c is FunctionCallContent or FunctionResultContent));
    }

    // An answer stored while v1.10.0 sent actions as text: the model wrote action lines and called nothing. Replayed,
    // those lines teach the next reply to do the same, so they are dropped.
    [Fact]
    public void Action_lines_a_model_wrote_as_text_are_not_sent_back()
    {
        var faked = Capture("add a task to update the runbook",
            answer: "Added the runbook task.\ncreate_item \"Update the runbook\": created (task, todo)\n- `set_status`: \"Review\" todo → done");
        var onlyFake = Capture("mark the review done", answer: "set_status \"Review\": todo → done");
        var current = Capture("make it P1", state: CaptureState.Running);

        var messages = ConversationHistory.Build([faked, onlyFake, current], current, _today);

        Assert.Equal(["user: add a task to update the runbook", "assistant: Added the runbook task.",
            "user: mark the review done", "assistant: (no changes)"], Texts(messages));
        Assert.Equal("Set the status of the runbook task first.", ConversationHistory.Answer("Set the status of the runbook task first."));
    }

    [Fact]
    public void A_stopped_capture_says_so_and_lists_its_actions_in_their_final_state()
    {
        var adr = Item("Write ADR", ItemStatus.Todo);
        var started = adr.Clone();
        started.Status = ItemStatus.Doing;
        var kept = Capture("start the ADR and close PLAT-301", state: CaptureState.Stopped, answer: "Moving OPS-88 to",
            actions: [Action(TrackerFunctions.SetStatus, adr, started)]);
        var rolledBack = Capture("start the ADR again", state: CaptureState.Stopped,
            actions: [Action(TrackerFunctions.SetStatus, adr, started, undone: new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc))]);
        var current = Capture("start the ADR", state: CaptureState.Running);

        var messages = ConversationHistory.Build([kept, rolledBack, current], current, _today);

        // The half-written answer is left out: the model only needs to know the user stopped it, and what stayed.
        Assert.Equal(
        [
            "user: start the ADR and close PLAT-301",
            $"assistant: call history_0_0 set_status(id={adr.Id}, status=doing)",
            "tool: history_0_0 → \"Write ADR\": todo → doing",
            "assistant: (stopped by the user)",
            "user: start the ADR again",
            $"assistant: call history_1_0 set_status(id={adr.Id}, status=doing)",
            "tool: history_1_0 → \"Write ADR\": todo → doing (undone by the user)",
            "assistant: (stopped by the user)",
        ], Texts(messages));
    }

    [Fact]
    public void Failed_and_running_captures_are_left_out()
    {
        var failed = Capture("remember the dentist", state: CaptureState.Failed);
        var ok = Capture("start PAY-1", answer: "Started.");
        var current = Capture("block it", state: CaptureState.Running);

        var messages = ConversationHistory.Build([failed, ok, current], current, _today);

        Assert.Equal(["user: start PAY-1", "assistant: Started."], Texts(messages));
    }

    [Fact]
    public void Status_changes_name_the_ticket_and_mark_undo_and_delete_states()
    {
        var todo = Item("Fix flaky checkout E2E test", key: "PAY-1423");
        var doing = todo.Clone();
        doing.Status = ItemStatus.Doing;
        var spike = Item("Spike: gRPC streaming");
        var lunch = Item("Lunch reminder");
        var notes = Item("Write notes");
        var notesP1 = notes.Clone();
        notesP1.Priority = 1;
        var capture = Capture("lots", actions:
        [
            Action(TrackerFunctions.SetStatus, todo, doing),
            Action(TrackerFunctions.UpdateItem, notes, notesP1, undone: DateTime.UtcNow),
            Action(TrackerFunctions.DeleteItem, spike, null, ActionState.NeedsConfirmation),
            Action(TrackerFunctions.DeleteItem, lunch, null, ActionState.Declined),
        ]);

        var lines = ConversationHistory.Summary(capture).ReplaceLineEndings("\n").Split('\n');

        Assert.Equal(
        [
            "set_status PAY-1423 \"Fix flaky checkout E2E test\": todo → doing",
            "update_item \"Write notes\": priority none → P1 (undone by the user)",
            "delete_item \"Spike: gRPC streaming\" (waiting for confirmation)",
            "delete_item \"Lunch reminder\" (user kept it)",
        ], lines);
    }

    [Fact]
    public void A_plan_capture_is_sent_as_plan_my_day_with_its_answer()
    {
        var plan = Capture("", answer: "Start with the blocked item.", source: CaptureSource.Plan);
        var current = Capture("ok, start it", state: CaptureState.Running);

        var messages = ConversationHistory.Build([plan, current], current, _today);

        Assert.Equal(["user: Plan my day.", "assistant: Start with the blocked item."], Texts(messages));
    }

    [Fact]
    public void A_capture_with_no_answer_and_no_actions_still_gets_an_assistant_turn()
    {
        var quiet = Capture("hmm");
        var current = Capture("next", state: CaptureState.Running);

        var messages = ConversationHistory.Build([quiet, current], current, _today);

        Assert.Equal(["user: hmm", "assistant: (no changes)"], Texts(messages));
    }

    [Fact]
    public void The_budget_keeps_the_newest_captures_and_drops_the_oldest_first()
    {
        // Ten captures of ~2,000 characters each: only the newest that fit in 12,000 are sent.
        var captures = Enumerable.Range(1, 10).Select(i => Capture($"#{i} " + new string('x', 1490), answer: new string('y', 500))).ToList();
        var current = Capture("now", state: CaptureState.Running);

        var messages = ConversationHistory.Build([.. captures, current], current, _today);

        var sent = messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text.Split(' ')[0]).ToList();
        Assert.Equal(["#5", "#6", "#7", "#8", "#9", "#10"], sent);
        Assert.True(messages.Sum(m => m.Text.Length) <= ConversationHistory.MaxCharacters);
    }

    [Fact]
    public void At_most_thirty_captures_are_sent()
    {
        var captures = Enumerable.Range(1, 40).Select(i => Capture($"#{i}", answer: "ok")).ToList();
        var current = Capture("now", state: CaptureState.Running);

        var messages = ConversationHistory.Build([.. captures, current], current, _today);

        Assert.Equal(ConversationHistory.MaxCaptures * 2, messages.Count);
        Assert.Equal("#11", messages[0].Text);
    }

    [Fact]
    public void Another_days_captures_never_count()
    {
        var yesterday = Capture("add a task to review Ana's PR", answer: "Added.", day: _today.AddDays(-1));
        var current = Capture("make it P1", state: CaptureState.Running);

        Assert.Empty(ConversationHistory.Build([yesterday, current], current, _today));

        // A capture made yesterday and processed after midnight (a late Retry) gets no history either.
        var late = Capture("retry me", state: CaptureState.Running, day: _today.AddDays(-1));
        Assert.Empty(ConversationHistory.Build([yesterday, late], late, _today));
    }

    [Fact]
    public void A_retried_capture_only_sees_what_came_before_it()
    {
        var first = Capture("one", answer: "1");
        var retried = Capture("two", state: CaptureState.Running);
        var later = Capture("three", answer: "3");

        var messages = ConversationHistory.Build([first, retried, later], retried, _today);

        Assert.Equal(["user: one", "assistant: 1"], Texts(messages));
    }

    // ---- v1.12.0: follow-up questions ------------------------------------------------------------------------

    private static readonly FollowUpQuestion _which = new("Which project?", [new("PAY", "Payments"), new("PLAT")]);

    [Fact]
    public void Questions_and_answers_replay_as_an_ask_user_call_and_its_result_between_the_actions()
    {
        var adr = Item("Write ADR");
        var doing = adr.Clone();
        doing.Status = ItemStatus.Doing;
        var ticket = Item("Payment retries bug", key: "PAY-1500");
        var earlier = Capture("start the ADR and add a ticket for the retries bug", answer: "Created PAY-1500.");
        earlier.Actions.Add(Action(TrackerFunctions.SetStatus, adr, doing));
        FollowUps.Ask(earlier, [_which]);
        FollowUps.Answer(earlier, [new FollowUpAnswer(Option: 0)]);
        earlier.Actions.Add(Action(TrackerFunctions.CreateItem, null, ticket));
        var current = Capture("make it P1", state: CaptureState.Running);

        var texts = Texts(ConversationHistory.Build([earlier, current], current, _today));

        Assert.Equal("user: start the ADR and add a ticket for the retries bug", texts[0]);
        Assert.StartsWith($"assistant: call history_0_0 set_status(id={adr.Id}, status=doing) | call history_0_q0 ask_user(questions=", texts[1]);
        Assert.Contains("\"question\":\"Which project?\"", texts[1]);
        Assert.Equal($"tool: history_0_0 → \"Write ADR\": todo → doing | history_0_q0 → The user answered:\n1. Which project? → PAY", texts[2]);
        Assert.StartsWith("assistant: call history_0_1 create_item(", texts[3]);
        Assert.StartsWith("tool: history_0_1 → PAY-1500", texts[4]);
        Assert.Equal("assistant: Created PAY-1500.", texts[5]);
        Assert.Equal(6, texts.Length);
    }

    [Fact]
    public void A_capture_still_waiting_for_answers_is_left_out()
    {
        var waiting = Capture("add a ticket", state: CaptureState.Waiting);
        FollowUps.Ask(waiting, [_which]);
        var current = Capture("what is open?", state: CaptureState.Running);

        Assert.Empty(ConversationHistory.Build([waiting, current], current, _today));
    }

    [Fact]
    public void Cancelled_questions_replay_as_cancelled_and_the_answer_says_stopped()
    {
        var cancelled = Capture("add a ticket", state: CaptureState.Stopped);
        FollowUps.Ask(cancelled, [_which]);
        var current = Capture("add a task to call Ana", state: CaptureState.Running);

        var texts = Texts(ConversationHistory.Build([cancelled, current], current, _today));

        Assert.Equal("tool: history_0_q0 → The user cancelled the questions. Nothing more was changed.", texts[2]);
        Assert.Equal("assistant: " + ConversationHistory.StoppedLine, texts[3]);
    }

    [Fact]
    public void A_plan_request_reads_questions_and_answers_as_text()
    {
        var earlier = Capture("add a ticket", answer: "Created it.");
        FollowUps.Ask(earlier, [_which, new FollowUpQuestion("What priority?", [new("P1"), new("P2")])]);
        FollowUps.Answer(earlier, [new FollowUpAnswer(Text: "the payments one"), FollowUpAnswer.Skip]);
        var plan = Capture("", source: CaptureSource.Plan, state: CaptureState.Running);

        var summary = Texts(ConversationHistory.Build([earlier, plan], plan, _today))[1];

        Assert.Contains("Asked: Which project? → the payments one", summary);
        Assert.Contains("Asked: What priority? → " + FollowUps.SkippedText, summary);
    }

    [Fact]
    public void An_answer_imitating_an_ask_user_call_is_dropped()
    {
        Assert.Equal("Ok.", ConversationHistory.Answer("ask_user(questions=[...])\nOk."));
    }
}
