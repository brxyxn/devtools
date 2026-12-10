using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.AI.Tests;

/// <summary>
/// v1.15.0: the Assistant's changes drive the clock exactly like the UI's (set_status, Undo, Roll back), and an
/// estimate said in passing reaches <c>estimateMinutes</c>.
/// </summary>
public class TimeTrackingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    private static TrackerHarness Harness()
    {
        var h = new TrackerHarness(new ScriptedChatClientFactory());
        h.Settings.Values[TrackerSettingKeys.TimeTracking] = true;
        return h;
    }

    private static async Task<TimeSpan> TotalAsync(TrackerHarness h, Guid id) =>
        (await h.Tracker.ItemTimesAsync([id], h.Tracker.Today, Ct)).GetValueOrDefault(id)?.Total ?? TimeSpan.Zero;

    [Fact]
    public async Task Set_status_starts_and_stops_the_clock_and_undo_stops_it_again()
    {
        await using var h = Harness();
        var item = await h.AddAsync("Write ADR");
        h.Model.Script = _ => [Call(TrackerFunctions.SetStatus, Args(("id", item.Id.ToString()), ("status", "doing"))), Say("Started it.")];

        var started = await h.CaptureAsync("started the ADR");
        Assert.Contains(h.Store.TimeEntries, e => e.IsRunning && e.ItemId == item.Id);
        h.Clock.Advance(TimeSpan.FromMinutes(25));

        h.Model.Script = _ => [Call(TrackerFunctions.SetStatus, Args(("id", item.Id.ToString()), ("status", "done"))), Say("Done.")];
        var finished = await h.CaptureAsync("finished the ADR");
        Assert.DoesNotContain(h.Store.TimeEntries, e => e.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(25), await TotalAsync(h, item.Id));

        // Undo the "done": Doing again, the clock runs; undo the "start": it stops.
        await h.Captures.UndoAsync(finished.Id, 0, Ct);
        Assert.Contains(h.Store.TimeEntries, e => e.IsRunning);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await h.Captures.UndoAsync(started.Id, 0, Ct);
        Assert.DoesNotContain(h.Store.TimeEntries, e => e.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(30), await TotalAsync(h, item.Id));
    }

    [Fact]
    public async Task Roll_back_of_a_stopped_reply_stops_the_clock_it_started()
    {
        var gate = new Gate();
        await using var h = Harness();
        var item = await h.AddAsync("Fix OPS-88 alert noise");
        h.Model.Script = _ => [Call(TrackerFunctions.SetStatus, Args(("id", item.Id.ToString()), ("status", "doing"))), Hold(gate)];

        var sent = await h.Captures.SubmitAsync("start OPS-88 and …", CaptureSource.Typed, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Contains(h.Store.TimeEntries, e => e.IsRunning && e.ItemId == item.Id);
        await h.Captures.StopAsync(sent.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, (await h.Captures.RollBackStoppedAsync(sent.Id, Ct)).Outcome);

        Assert.Equal(ItemStatus.Todo, (await h.Tracker.GetAsync(item.Id, Ct))!.Status);
        Assert.DoesNotContain(h.Store.TimeEntries, e => e.IsRunning);
    }

    [Fact]
    public async Task About_30_min_sets_estimate_minutes_on_create_and_update_changes_it()
    {
        await using var h = Harness();
        h.Model.Script = _ => [Call(TrackerFunctions.CreateItem, Args(("kind", "task"), ("title", "Review Ana's PR"), ("estimateMinutes", 30))), Say("Added.")];

        var capture = await h.CaptureAsync("add a task to review Ana's PR, about 30 min");

        var item = Assert.Single(await h.TodayAsync());
        Assert.Equal(30, item.EstimateMinutes);
        Assert.Equal(ActionState.Applied, Assert.Single(capture.Actions).State);
        // The model is told when to set it.
        Assert.Contains("estimateMinutes", h.Model.Last!.Requests[0][0].Text, StringComparison.Ordinal);

        h.Clock.Advance(TimeSpan.FromMinutes(1)); // captures are ordered by time
        h.Model.Script = _ => [Call(TrackerFunctions.UpdateItem, Args(("id", item.Id.ToString()), ("estimateMinutes", 120))), Say("Updated.")];
        await h.CaptureAsync("actually that's more like two hours");
        Assert.Equal(120, (await h.Tracker.GetAsync(item.Id, Ct))!.EstimateMinutes);

        // Undo puts the old estimate back (from the item snapshot).
        var last = (await h.Captures.LastUndoableAsync(h.Tracker.Today, Ct))!.Value;
        await h.Captures.UndoAsync(last.Capture.Id, last.Action.Index, Ct);
        Assert.Equal(30, (await h.Tracker.GetAsync(item.Id, Ct))!.EstimateMinutes);
    }
}
