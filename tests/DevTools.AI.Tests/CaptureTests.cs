using System.Net;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using Microsoft.Extensions.AI;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.AI.Tests;

public class CaptureTests
{
    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public async Task One_capture_becomes_three_actions_each_with_its_own_undo()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Calls(
                (TrackerFunctions.CreateItem, Args(("kind", "ticket"), ("title", "Refund flow"), ("ticketKey", "PAY-1423"), ("status", "doing"))),
                (TrackerFunctions.CreateItem, Args(("kind", "ticket"), ("title", "Alert noise"), ("ticketKey", "OPS-88"), ("status", "blocked"), ("blockedNote", "infra rotates creds"))),
                (TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Call Ana"), ("due", "14:00")))),
            Say("Added three items.")));

        var capture = await h.CaptureAsync("started PAY-1423, OPS-88 blocked until infra rotates creds, call Ana at 2pm");

        Assert.Equal(CaptureState.Completed, capture.State);
        Assert.Equal("Added three items.", capture.ResponseText);
        Assert.Equal([0, 1, 2], capture.Actions.Select(a => a.Index));
        Assert.All(capture.Actions, a => Assert.Equal(ActionState.Applied, a.State));
        var items = await h.TodayAsync();
        Assert.Equal(["Refund flow", "Alert noise", "Call Ana"], items.Select(i => i.Title));
        Assert.Equal(ItemStatus.Blocked, items[1].Status);
        Assert.Equal("infra rotates creds", items[1].BlockedNote);
        // 14:00 local (UTC here) on today.
        Assert.Equal(new DateTime(2026, 12, 2, 14, 0, 0, DateTimeKind.Utc), items[2].DueUtc);

        // Undo the second card: only that item goes away; Redo brings it back.
        await h.Captures.UndoAsync(capture.Id, 1, TestContext.Current.CancellationToken);
        Assert.Equal(["Refund flow", "Call Ana"], (await h.TodayAsync()).Select(i => i.Title));
        Assert.NotNull((await h.Store.GetCaptureAsync(capture.Id, TestContext.Current.CancellationToken))!.Actions[1].UndoneUtc);

        await h.Captures.RedoAsync(capture.Id, 1, TestContext.Current.CancellationToken);
        Assert.Equal(3, (await h.TodayAsync()).Count);
    }

    [Fact]
    public async Task Every_change_function_applies_and_undoes_to_the_exact_before_state()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var item = await h.AddAsync("Rotate creds");
        var id = item.Id.ToString();
        var cases = new (string Function, Dictionary<string, object?> Args, Func<Item, bool> Applied)[]
        {
            (TrackerFunctions.SetStatus, Args(("id", id), ("status", "doing")), i => i.Status == ItemStatus.Doing),
            (TrackerFunctions.UpdateItem, Args(("id", id), ("title", "Rotate DB creds"), ("priority", 1)), i => i is { Title: "Rotate DB creds", Priority: 1 }),
            (TrackerFunctions.Reschedule, Args(("id", id), ("day", "2026-12-04")), i => i.Day == new DateOnly(2026, 12, 4)),
            (TrackerFunctions.LinkTicket, Args(("id", id), ("key", "OPS-91")), i => i.TicketKey == "OPS-91"),
        };

        foreach (var (function, args, applied) in cases)
        {
            var before = (await h.Store.GetAsync(item.Id, TestContext.Current.CancellationToken))!;
            h.Model.Script = _ => [Call(function, args), Say("Done.")];

            var capture = await h.CaptureAsync("change it");

            var action = Assert.Single(capture.Actions);
            Assert.Equal(ActionState.Applied, action.State);
            Assert.True(applied((await h.Store.GetAsync(item.Id, TestContext.Current.CancellationToken))!), function);

            await h.Captures.UndoAsync(capture.Id, 0, TestContext.Current.CancellationToken);
            var after = (await h.Store.GetAsync(item.Id, TestContext.Current.CancellationToken))!;
            Assert.Equal(ItemSnapshots.Write(Without(before)), ItemSnapshots.Write(Without(after)));
        }
    }

    // UpdatedUtc changes on every write; everything else must be back exactly.
    private static Item Without(Item item)
    {
        var copy = item.Clone();
        copy.UpdatedUtc = default;
        return copy;
    }

    [Fact]
    public async Task Delete_waits_for_confirmation_and_keep_changes_nothing()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var item = await h.AddAsync("Old note");
        h.Model.Script = _ => [Call(TrackerFunctions.DeleteItem, Args(("id", item.Id.ToString()))), Say("Asked to confirm.")];

        var capture = await h.CaptureAsync("delete the old note");

        Assert.Equal(ActionState.NeedsConfirmation, Assert.Single(capture.Actions).State);
        Assert.Single(await h.TodayAsync()); // still there

        var kept = await h.Captures.ConfirmDeleteAsync(capture.Id, 0, delete: false, TestContext.Current.CancellationToken);
        Assert.Equal(ActionState.Declined, kept!.Actions[0].State);
        Assert.Single(await h.TodayAsync());

        var second = await h.CaptureAsync("delete it, really");
        var deleted = await h.Captures.ConfirmDeleteAsync(second.Id, 0, delete: true, TestContext.Current.CancellationToken);
        Assert.Equal(ActionState.Applied, deleted!.Actions[0].State);
        Assert.Empty(await h.TodayAsync());

        // A confirmed delete has an Undo like any other change.
        await h.Captures.UndoAsync(second.Id, 0, TestContext.Current.CancellationToken);
        Assert.Single(await h.TodayAsync());
    }

    [Fact]
    public async Task Unknown_ids_are_rejected_and_change_nothing()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.SetStatus, Args(("id", Guid.NewGuid().ToString()), ("status", "done"))),
            Say("Sorry.")));
        await h.AddAsync("Real item");

        var capture = await h.CaptureAsync("finish the thing");

        var action = Assert.Single(capture.Actions);
        Assert.Equal(ActionState.Rejected, action.State);
        Assert.Contains("Unknown item id", action.Detail, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task A_ticket_key_works_as_an_id()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.SetStatus, Args(("id", "PAY-1423"), ("status", "done"))),
            Say("Done.")));
        await h.AddAsync("Review PAY-1423 refund flow");

        await h.CaptureAsync("finished PAY-1423");

        Assert.Equal(ItemStatus.Done, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task At_most_twenty_changes_per_capture()
    {
        var calls = Enumerable.Range(1, 25)
            .Select(i => (TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", $"Item {i}"))))
            .ToArray();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Calls(calls), Say("Done.")));

        var capture = await h.CaptureAsync("make lots of things");

        Assert.Equal(TrackerFunctions.MaxActions, capture.Actions.Count(a => a.State == ActionState.Applied));
        Assert.Equal(20, (await h.TodayAsync()).Count);
        Assert.All(capture.Actions.Where(a => a.State != ActionState.Applied), a => Assert.Equal(ActionState.Rejected, a.State));
    }

    [Fact]
    public async Task A_rate_limit_keeps_the_text_and_rolls_back_what_was_already_applied()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Half done"))),
            Fail(new HttpRequestException("Too Many Requests", null, HttpStatusCode.TooManyRequests))));
        await h.AddAsync("Existing");

        var capture = await h.CaptureAsync("something big");

        Assert.Equal(CaptureState.Failed, capture.State);
        Assert.Equal(CaptureError.RateLimited, capture.Error);
        Assert.Equal("something big", capture.Text);
        Assert.Empty(capture.Actions);
        Assert.Equal(["Existing"], (await h.TodayAsync()).Select(i => i.Title));

        // Retry runs the same text again; this time the model answers.
        h.Model.Script = _ => [Call(TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Second try"))), Say("Done.")];
        var finished = new TaskCompletionSource();
        h.Captures.Updated += c =>
        {
            if (c.Id == capture.Id && c.State == CaptureState.Completed)
            {
                finished.TrySetResult();
            }
        };
        await h.Captures.RetryAsync(capture.Id, TestContext.Current.CancellationToken);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(["Existing", "Second try"], (await h.TodayAsync()).Select(i => i.Title));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CaptureError.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CaptureError.Provider)]
    public async Task Provider_errors_are_classified(HttpStatusCode status, CaptureError expected)
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Fail(new HttpRequestException("boom", null, status))));

        var capture = await h.CaptureAsync("anything");

        Assert.Equal(expected, capture.Error);
        Assert.StartsWith(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), capture.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_network_failure_is_reported_as_network()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Fail(new HttpRequestException("No such host"))));

        var capture = await h.CaptureAsync("anything");

        Assert.Equal(CaptureError.Network, capture.Error);
    }

    [Fact]
    public async Task Without_a_key_the_text_becomes_a_plain_task()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(), withKey: false);

        var capture = await h.CaptureAsync("Review PAY-1423 refund flow\nwith the payments team");

        Assert.Null(capture.Provider);
        Assert.Empty(h.Model.Configs); // no model was called
        var item = Assert.Single(await h.TodayAsync());
        Assert.Equal("Review PAY-1423 refund flow", item.Title);
        Assert.Equal("with the payments team", item.Details);
        Assert.Equal("PAY-1423", item.TicketKey);
    }

    [Fact]
    public async Task Plan_my_day_offers_only_read_only_functions_and_changes_nothing()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.PlanDay, []),
            Say("Start with the blocked item.")));
        await h.AddAsync("Rotate creds", ItemStatus.Blocked);

        var capture = await h.Captures.SubmitAndWaitAsync("", CaptureSource.Plan, TestContext.Current.CancellationToken);

        Assert.Equal("Start with the blocked item.", capture.ResponseText);
        Assert.Empty(capture.Actions); // read-only calls are not recorded
        var system = h.Model.Last!.Requests[0][0].Text;
        Assert.Contains("planning request", system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_function_called_during_planning_is_not_available()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Sneaky"))),
            Say("Done.")));

        await h.Captures.SubmitAndWaitAsync("", CaptureSource.Plan, TestContext.Current.CancellationToken);

        Assert.Empty(await h.TodayAsync());
    }

    [Fact]
    public async Task The_system_prompt_lists_open_items_with_ids_and_the_local_date()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Say("Ok.")));
        var item = await h.AddAsync("Fix OPS-88 alert noise");

        await h.CaptureAsync("what is open?");

        var system = h.Model.Last!.Requests[0][0].Text;
        Assert.Contains("Wednesday 2026-12-02", system, StringComparison.Ordinal);
        Assert.Contains(item.Id.ToString(), system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_second_capture_sees_the_first_as_its_message_call_result_and_answer()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Review Ana's PR"))),
            Say("Added the review.")));
        await h.CaptureAsync("add a task to review Ana's PR");
        var review = Assert.Single(await h.TodayAsync());

        // The fake model resolves "it" the way a real one would: from the earlier messages.
        h.Model.Script = _ => [Call(TrackerFunctions.UpdateItem, Args(("id", review.Id.ToString()), ("priority", 1))), Say("Made it P1.")];
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        var second = await h.CaptureAsync("make it P1");

        // v1.11.0 fix: the earlier action arrives as a real call and its result, like the tool loop sends them,
        // not as a text line the model could imitate.
        var request = h.Model.Last!.Requests[0];
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.User], request.Select(m => m.Role));
        Assert.Equal("add a task to review Ana's PR", request[1].Text);
        var call = Assert.IsType<FunctionCallContent>(Assert.Single(request[2].Contents));
        Assert.Equal(TrackerFunctions.CreateItem, call.Name);
        Assert.Equal("Review Ana's PR", call.Arguments!["title"]);
        var result = Assert.IsType<FunctionResultContent>(Assert.Single(request[3].Contents));
        Assert.Equal(call.CallId, result.CallId);
        Assert.Contains("\"Review Ana's PR\": created", result.Result?.ToString(), StringComparison.Ordinal);
        Assert.Equal("Added the review.", request[4].Text);
        Assert.Equal("make it P1", request[5].Text);
        Assert.Contains("current truth", request[0].Text, StringComparison.Ordinal);

        // The earlier item was changed, no new one was created.
        Assert.Equal(CaptureState.Completed, second.State);
        var item = Assert.Single(await h.TodayAsync());
        Assert.Equal(1, item.Priority);
    }

    [Fact]
    public async Task After_midnight_the_conversation_starts_empty()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Say("Ok.")));
        await h.CaptureAsync("add a task to review Ana's PR");

        h.Clock.Advance(TimeSpan.FromDays(1));
        await h.CaptureAsync("make it P1");

        var request = h.Model.Last!.Requests[0];
        Assert.Equal([ChatRole.System, ChatRole.User], request.Select(m => m.Role));
        Assert.Equal("make it P1", request[1].Text);
    }
}
