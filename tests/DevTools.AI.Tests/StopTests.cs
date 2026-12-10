using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.AI.Tests;

/// <summary>
/// v1.11.0: stopping a reply (Esc / Stop), then Roll back or Keep. The fake model holds its answer at a
/// <see cref="Gate"/>, so the test decides exactly when the reply is "still being written".
/// </summary>
public class StopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    private static Turn StartIt(Item item) => Call(TrackerFunctions.SetStatus, Args(("id", item.Id.ToString()), ("status", "doing")));

    // Sends a capture without waiting for it, then waits until the model is holding its answer.
    private static async Task<CaptureMessage> SendAndHoldAsync(TrackerHarness h, Gate gate, string text = "start the ADR, move OPS-88 to tomorow")
    {
        var capture = await h.Captures.SubmitAsync(text, CaptureSource.Typed, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        return capture;
    }

    [Fact]
    public async Task Stop_while_streaming_keeps_the_partial_text_and_what_was_applied()
    {
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var adr = await h.AddAsync("Write ADR");
        h.Model.Script = _ => [StartIt(adr), Hold(gate, "Moving OPS-88 to tomorrow")];

        var sent = await SendAndHoldAsync(h, gate);
        var result = await h.Captures.StopAsync(sent.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        var stopped = result.Capture!;
        Assert.Equal(CaptureState.Stopped, stopped.State);
        Assert.Equal("Moving OPS-88 to tomorrow", stopped.ResponseText);
        Assert.Null(stopped.StopResolution); // the question is open
        var action = Assert.Single(stopped.Actions);
        Assert.Equal(ActionState.Applied, action.State);
        Assert.Null(action.UndoneUtc);
        Assert.True(gate.Cancelled, "the provider call was cancelled, not left running");
        // Unlike a failure, nothing was rolled back automatically.
        Assert.Equal(ItemStatus.Doing, Assert.Single(await h.TodayAsync()).Status);
        // Saved, so a reload shows the same state.
        Assert.Equal(CaptureState.Stopped, (await h.Store.GetCaptureAsync(sent.Id, Ct))!.State);
        Assert.False(h.Captures.IsRunning(sent.Id));
    }

    [Fact]
    public async Task Stopping_a_queued_capture_never_calls_the_client()
    {
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Hold(gate)));
        var first = await SendAndHoldAsync(h, gate, "first");
        var second = await h.Captures.SubmitAsync("second, sent by mistake", CaptureSource.Typed, Ct);

        var result = await h.Captures.StopAsync(second.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        Assert.Equal(CaptureState.Stopped, result.Capture!.State);
        Assert.Empty(result.Capture.Actions);
        Assert.Null(result.Capture.StopResolution);

        // The first one finishes normally; the worker then skips the stopped one.
        gate.Open();
        Assert.Equal(CaptureState.Completed, (await h.Captures.SubmitAndWaitAsync("third", CaptureSource.Typed, Ct)).State);
        Assert.Equal(CaptureState.Completed, (await h.Store.GetCaptureAsync(first.Id, Ct))!.State);
        Assert.Equal(CaptureState.Stopped, (await h.Store.GetCaptureAsync(second.Id, Ct))!.State);
        Assert.Equal(2, h.Model.Configs.Count); // first and third; never the stopped one
    }

    [Fact]
    public async Task Roll_back_restores_the_item_marks_the_action_undone_and_is_saved()
    {
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var adr = await h.AddAsync("Write ADR");
        h.Model.Script = _ => [StartIt(adr), Hold(gate)];
        var sent = await SendAndHoldAsync(h, gate);
        await h.Captures.StopAsync(sent.Id, Ct);

        var result = await h.Captures.RollBackStoppedAsync(sent.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
        var saved = (await h.Store.GetCaptureAsync(sent.Id, Ct))!;
        Assert.Equal(StopResolution.RolledBack, saved.StopResolution);
        Assert.NotNull(Assert.Single(saved.Actions).UndoneUtc); // the card shows struck through, with Redo

        // Asked once: a second answer is refused.
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.RollBackStoppedAsync(sent.Id, Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.KeepStoppedAsync(sent.Id, Ct)).Outcome);

        // Redo on the card still works after a roll back.
        await h.Captures.RedoAsync(sent.Id, 0, Ct);
        Assert.Equal(ItemStatus.Doing, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task Keep_leaves_the_change_with_its_undo_and_is_saved()
    {
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var adr = await h.AddAsync("Write ADR");
        h.Model.Script = _ => [StartIt(adr), Hold(gate)];
        var sent = await SendAndHoldAsync(h, gate);
        await h.Captures.StopAsync(sent.Id, Ct);

        var result = await h.Captures.KeepStoppedAsync(sent.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        Assert.Equal(StopResolution.Kept, (await h.Store.GetCaptureAsync(sent.Id, Ct))!.StopResolution);
        Assert.Equal(ItemStatus.Doing, Assert.Single(await h.TodayAsync()).Status);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.RollBackStoppedAsync(sent.Id, Ct)).Outcome);

        // Undo is still on the card, and Mod+Z ("undo last AI action") finds it.
        var last = await h.Captures.LastUndoableAsync(h.Tracker.Today, Ct);
        Assert.Equal(sent.Id, last!.Value.Capture.Id);
        await h.Captures.UndoAsync(sent.Id, 0, Ct);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task A_delete_waiting_for_confirmation_is_kept_not_deleted()
    {
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var note = await h.AddAsync("Spike: gRPC streaming");
        h.Model.Script = _ => [Call(TrackerFunctions.DeleteItem, Args(("id", note.Id.ToString()))), Hold(gate)];
        var sent = await SendAndHoldAsync(h, gate, "drop the gRPC spike");

        var stopped = (await h.Captures.StopAsync(sent.Id, Ct)).Capture!;

        Assert.Equal(ActionState.Declined, Assert.Single(stopped.Actions).State);
        Assert.Single(await h.TodayAsync()); // not deleted
        Assert.Null(await h.Captures.ConfirmDeleteAsync(sent.Id, 0, delete: true, Ct)); // no longer a question
        Assert.Single(await h.TodayAsync());
    }

    [Fact]
    public async Task Stop_answers_not_found_and_conflict()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Say("Ok.")));
        var done = await h.CaptureAsync("hello");

        Assert.Equal(CaptureOutcome.NotFound, (await h.Captures.StopAsync(Guid.NewGuid(), Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.StopAsync(done.Id, Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.RollBackStoppedAsync(done.Id, Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.KeepStoppedAsync(done.Id, Ct)).Outcome);
    }

    [Fact]
    public async Task Nothing_is_applied_after_the_stop()
    {
        // The model asked for a change, but the stop came first: the function refuses before writing.
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var adr = await h.AddAsync("Write ADR");
        var capture = new CaptureMessage { Id = Guid.NewGuid(), Day = h.Tracker.Today, Text = "start it", State = CaptureState.Running };
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        var functions = new TrackerFunctions(capture, h.Tracker, () => { }, stop.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => functions.SetStatusAsync(adr.Id.ToString(), "doing"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => functions.CreateItemAsync("task", "Another"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => functions.DeleteItemAsync(adr.Id.ToString()));

        Assert.Empty(capture.Actions);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task A_timeout_still_rolls_back_automatically()
    {
        // Regression: only the user's stop keeps applied actions; a timeout undoes them as before.
        var gate = new Gate();
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        h.Worker.TimeoutFor = _ => TimeSpan.FromMilliseconds(300);
        var adr = await h.AddAsync("Write ADR");
        h.Model.Script = _ => [StartIt(adr), Hold(gate, "Moving")];

        var capture = await h.CaptureAsync("start the ADR");

        Assert.Equal(CaptureState.Failed, capture.State);
        Assert.Equal(CaptureError.Timeout, capture.Error);
        Assert.Empty(capture.Actions);
        Assert.Null(capture.ResponseText);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
    }
}
