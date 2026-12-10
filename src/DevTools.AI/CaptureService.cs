using System.Collections.Concurrent;
using System.Threading.Channels;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTools.AI;

/// <summary>
/// Entry point for captures from the page and the REST API. A capture with an AI provider is queued and processed
/// by <see cref="CaptureWorker"/>; without one it becomes a plain task at once. Undo, Redo and the delete
/// confirmation of individual actions also go through here.
/// </summary>
public sealed class CaptureService(
    TrackerService tracker,
    ITrackerStore store,
    AiSettings ai,
    CaptureQueue queue,
    TimeProvider clock)
{
    public const int MaxTextLength = 4000;

    // v1.11.0: every capture that is queued or running, so StopAsync can reach its cancellation token.
    // DEV NOTE: ConcurrentDictionary is a thread-safe map (Go: a map behind a sync.Mutex, or sync.Map). The page's
    // circuit, the REST API and the worker all touch it from different threads.
    private readonly ConcurrentDictionary<Guid, CaptureJob> _jobs = new();

    // v1.12.0: answering and cancelling a waiting capture read, check and write it in steps; one at a time, so two
    // answers (two tabs, or the page and the REST API) can't both continue it. DEV NOTE: SemaphoreSlim(1, 1) is the
    // async-friendly mutex (Go: sync.Mutex; a `lock` block can't contain an await).
    private readonly SemaphoreSlim _waiting = new(1, 1);

    /// <summary>
    /// Raised whenever a capture changes: queued, a streamed piece of text, an applied action, finished, failed,
    /// undone. The argument is a copy, safe to keep and render.
    /// </summary>
    public event Action<CaptureMessage>? Updated;

    /// <summary>
    /// Starts a capture. Returns at once: with AI the capture is <see cref="CaptureState.Running"/> and
    /// <see cref="Updated"/> reports its progress; without AI it is already completed with one <c>create_item</c>.
    /// </summary>
    public async Task<CaptureMessage> SubmitAsync(string text, CaptureSource source, CancellationToken ct = default)
    {
        var started = await StartAsync(text, source, ct);
        return CaptureCopies.Copy(started.Capture);
    }

    /// <summary>Starts a capture and waits until it has finished (the REST API's POST /api/captures).</summary>
    public async Task<CaptureMessage> SubmitAndWaitAsync(string text, CaptureSource source, CancellationToken ct = default)
    {
        var started = await StartAsync(text, source, ct);
        return started.Done is null ? CaptureCopies.Copy(started.Capture) : await started.Done.WaitAsync(ct);
    }

    /// <summary>Runs a failed capture again with the same text (the error callout's Retry).</summary>
    public async Task RetryAsync(Guid captureId, CancellationToken ct = default)
    {
        var capture = await store.GetCaptureAsync(captureId, ct);
        if (capture is null || capture.State != CaptureState.Failed)
        {
            return;
        }

        var config = await ActiveConfigAsync(ct);
        if (config is null)
        {
            return;
        }

        capture.State = CaptureState.Running;
        capture.Error = null;
        capture.ErrorText = null;
        capture.RetryAfterSeconds = null;
        capture.ResponseText = null;
        capture.Actions.Clear();
        // A retry starts over, so earlier questions and answers go too (the model may ask again).
        capture.QuestionsJson = null;
        capture.AnswersJson = null;
        capture.Provider = AiProviders.Name(config.Provider);
        capture.Model = config.Model;
        await store.SaveCaptureAsync(capture, ct);
        Raise(capture);
        await EnqueueAsync(new CaptureJob(capture, config), ct);
    }

    /// <summary>True while the capture is queued or running (its Stop button is live).</summary>
    public bool IsRunning(Guid captureId) => _jobs.ContainsKey(captureId);

    /// <summary>
    /// v1.11.0: stops a queued or running capture (Esc / Stop, <c>POST /api/captures/{id}/stop</c>). Waits until
    /// the worker has let go of it, so the result is the final state. Actions already applied stay applied; a delete
    /// still waiting for confirmation is declined.
    /// </summary>
    public async Task<CaptureResult> StopAsync(Guid captureId, CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(captureId, out var job))
        {
            // v1.12.0: nothing runs while follow-up questions wait; stopping cancels them.
            return await CancelQuestionsAsync(captureId, ct);
        }

        // DEV NOTE: Cancel() is `cancel()` from Go's context.WithCancel, or `controller.abort()` in TS. Everything
        // holding the token (HTTP request, function loop, ThrowIfStopped) sees it at its next check.
        await job.Cancellation.CancelAsync();

        // Still in the queue: claim it before the worker does, so it never reaches the provider.
        if (job.TrySkip())
        {
            MarkStopped(job.Capture);
            await store.SaveCaptureAsync(job.Capture, CancellationToken.None);
            Raise(job.Capture);
            Finish(job, job.Capture);
        }

        var result = await job.Done.Task.WaitAsync(ct);
        // The provider may have finished in the same instant: then there was nothing left to stop.
        return result.State == CaptureState.Stopped ? CaptureResult.Ok(result) : CaptureResult.Conflict(result);
    }

    /// <summary>
    /// v1.12.0: the user's answers to the open follow-up questions (<c>POST /api/captures/{id}/answers</c>). They
    /// are stored, and the same capture is queued again: the model continues right after its <c>ask_user</c> call.
    /// Conflict when the capture is not waiting (or is from another day); Invalid when the answers don't fit.
    /// </summary>
    public async Task<CaptureResult> AnswerAsync(Guid captureId, IReadOnlyList<FollowUpAnswer> answers, CancellationToken ct = default)
    {
        await _waiting.WaitAsync(ct);
        try
        {
            var capture = await store.GetCaptureAsync(captureId, ct);
            if (capture is null)
            {
                return CaptureResult.NotFound;
            }

            // A question left waiting on an earlier day stays unanswered: the new day's conversation starts fresh.
            if (capture.State != CaptureState.Waiting || capture.Day != tracker.Today || FollowUps.Open(capture) is not { } round)
            {
                return CaptureResult.Conflict(capture);
            }

            if (FollowUps.Validate(round.Questions, answers) is { } error)
            {
                return CaptureResult.Invalid(capture, error);
            }

            var config = await ActiveConfigAsync(ct);
            if (config is null)
            {
                return CaptureResult.Invalid(capture, "No AI provider is set up to continue. Add a key in Settings → AI providers.");
            }

            FollowUps.Answer(capture, [.. answers.Select(a => a with { Text = string.IsNullOrWhiteSpace(a.Text) ? null : a.Text.Trim() })]);
            capture.State = CaptureState.Running;
            capture.Provider = AiProviders.Name(config.Provider);
            capture.Model = config.Model;
            await store.SaveCaptureAsync(capture, ct);
            Raise(capture);
            await EnqueueAsync(new CaptureJob(capture, config), ct);
            return CaptureResult.Ok(capture);
        }
        finally
        {
            _waiting.Release();
        }
    }

    // Esc / Stop while questions wait: the capture ends Stopped; anything applied before ask_user gets the v1.11.0
    // roll back / keep question.
    private async Task<CaptureResult> CancelQuestionsAsync(Guid captureId, CancellationToken ct)
    {
        await _waiting.WaitAsync(ct);
        try
        {
            var capture = await store.GetCaptureAsync(captureId, ct);
            if (capture is null)
            {
                return CaptureResult.NotFound;
            }

            if (capture.State != CaptureState.Waiting)
            {
                return CaptureResult.Conflict(capture);
            }

            MarkStopped(capture);
            await store.SaveCaptureAsync(capture, ct);
            Raise(capture);
            return CaptureResult.Ok(capture);
        }
        finally
        {
            _waiting.Release();
        }
    }

    /// <summary>The stop card's Roll back: undoes the stopped capture's applied actions, newest first.</summary>
    public Task<CaptureResult> RollBackStoppedAsync(Guid captureId, CancellationToken ct = default) =>
        ResolveStopAsync(captureId, StopResolution.RolledBack, async capture =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var action in capture.Actions.Where(a => a is { State: ActionState.Applied, UndoneUtc: null, ItemId: not null }).Reverse())
            {
                // The same restore as each card's Undo, so every card shows struck through with Redo.
                await tracker.RestoreAsync(action.ItemId!.Value, ItemSnapshots.Read(action.BeforeJson), ct);
                action.UndoneUtc = now;
            }
        }, ct);

    /// <summary>The stop card's Keep it: the changes stay, the question is closed.</summary>
    public Task<CaptureResult> KeepStoppedAsync(Guid captureId, CancellationToken ct = default) =>
        ResolveStopAsync(captureId, StopResolution.Kept, _ => Task.CompletedTask, ct);

    /// <summary>Creates a plain task from a capture's text (no AI), e.g. after a provider error.</summary>
    public Task<ItemChange> SavePlainTaskAsync(string text, CancellationToken ct = default) =>
        tracker.CreateAsync(PlainTask(text), ct);

    /// <summary>Restores the item from before the action. The card then offers Redo.</summary>
    public Task<CaptureMessage?> UndoAsync(Guid captureId, int index, CancellationToken ct = default) =>
        ChangeActionAsync(captureId, index, async (capture, action) =>
        {
            if (action is not { State: ActionState.Applied, UndoneUtc: null, ItemId: { } id })
            {
                return false;
            }

            await tracker.RestoreAsync(id, ItemSnapshots.Read(action.BeforeJson), ct);
            action.UndoneUtc = clock.GetUtcNow().UtcDateTime;
            return true;
        }, ct);

    /// <summary>Applies the action's after-snapshot again.</summary>
    public Task<CaptureMessage?> RedoAsync(Guid captureId, int index, CancellationToken ct = default) =>
        ChangeActionAsync(captureId, index, async (capture, action) =>
        {
            if (action is not { State: ActionState.Applied, UndoneUtc: not null, ItemId: { } id })
            {
                return false;
            }

            await tracker.RestoreAsync(id, ItemSnapshots.Read(action.AfterJson), ct);
            action.UndoneUtc = null;
            return true;
        }, ct);

    /// <summary>The user's answer on a delete confirm card: Delete (soft delete, can be undone) or Keep.</summary>
    public Task<CaptureMessage?> ConfirmDeleteAsync(Guid captureId, int index, bool delete, CancellationToken ct = default) =>
        ChangeActionAsync(captureId, index, async (capture, action) =>
        {
            if (action is not { State: ActionState.NeedsConfirmation, ItemId: { } id })
            {
                return false;
            }

            if (!delete)
            {
                action.State = ActionState.Declined;
                return true;
            }

            try
            {
                var change = await tracker.DeleteAsync(id, ct);
                action.BeforeJson = ItemSnapshots.Write(change.Before);
                action.AfterJson = ItemSnapshots.Write(change.After);
                action.State = ActionState.Applied;
            }
            catch (UnknownItemException)
            {
                action.State = ActionState.Rejected;
                action.Detail = "The item no longer exists.";
            }

            return true;
        }, ct);

    /// <summary>The newest applied, not undone action of the day (Mod+Z "Undo last AI action").</summary>
    public async Task<(CaptureMessage Capture, AppliedAction Action)?> LastUndoableAsync(DateOnly day, CancellationToken ct = default)
    {
        var captures = await store.CapturesAsync(day, ct);
        foreach (var capture in captures.Where(c => c.State is CaptureState.Completed or CaptureState.Stopped).Reverse())
        {
            var action = capture.Actions.LastOrDefault(a => a is { State: ActionState.Applied, UndoneUtc: null });
            if (action is not null)
            {
                return (capture, action);
            }
        }

        return null;
    }

    public Task<IReadOnlyList<CaptureMessage>> CapturesAsync(DateOnly day, CancellationToken ct = default) => store.CapturesAsync(day, ct);

    /// <summary>Called by the worker for every change to a running capture.</summary>
    internal void Raise(CaptureMessage capture) => Updated?.Invoke(CaptureCopies.Copy(capture));

    /// <summary>The job is over (by the worker, or by StopAsync for one that never started): release waiters.</summary>
    internal void Finish(CaptureJob job, CaptureMessage result)
    {
        // Remove only this job: a Retry of the same capture may already have queued a new one under the same id.
        _jobs.TryRemove(KeyValuePair.Create(job.Capture.Id, job));
        job.Done.TrySetResult(CaptureCopies.Copy(result));
    }

    /// <summary>
    /// Final state of a stopped capture: kept actions stay, a pending delete becomes "kept, not deleted", streamed
    /// text stays. The stop question is open (null) only when something was applied.
    /// </summary>
    internal static void MarkStopped(CaptureMessage capture)
    {
        foreach (var action in capture.Actions.Where(a => a.State == ActionState.NeedsConfirmation))
        {
            action.State = ActionState.Declined;
            action.Detail = "Cancelled by the stop";
        }

        capture.ResponseText = string.IsNullOrWhiteSpace(capture.ResponseText) ? null : capture.ResponseText.Trim();
        capture.State = CaptureState.Stopped;
        capture.StopResolution = null;
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private async Task<(CaptureMessage Capture, Task<CaptureMessage>? Done)> StartAsync(string text, CaptureSource source, CancellationToken ct)
    {
        var clean = text.Trim();
        if (clean.Length == 0 && source != CaptureSource.Plan)
        {
            throw new ArgumentException("Type or say something first.", nameof(text));
        }

        if (clean.Length > MaxTextLength)
        {
            throw new ArgumentException($"A capture can be at most {MaxTextLength:N0} characters.", nameof(text));
        }

        var capture = new CaptureMessage
        {
            Id = Guid.NewGuid(),
            Day = tracker.Today,
            Source = source,
            Text = source == CaptureSource.Plan ? "Plan my day" : clean,
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
            State = CaptureState.Running,
        };

        var config = await ActiveConfigAsync(ct);
        if (config is null)
        {
            if (source == CaptureSource.Plan)
            {
                throw new InvalidOperationException("Planning needs an AI provider. Add a key in Settings → AI providers.");
            }

            // AI is off: the text becomes one plain task. Recorded like an AI action so REST callers get the same shape.
            var change = await tracker.CreateAsync(PlainTask(clean), ct);
            capture.Actions.Add(new AppliedAction
            {
                CaptureId = capture.Id,
                FunctionName = TrackerFunctions.CreateItem,
                ItemId = change.After.Id,
                State = ActionState.Applied,
                AfterJson = ItemSnapshots.Write(change.After),
            });
            capture.State = CaptureState.Completed;
            await store.SaveCaptureAsync(capture, ct);
            Raise(capture);
            return (capture, null);
        }

        capture.Provider = AiProviders.Name(config.Provider);
        capture.Model = config.Model;
        await store.SaveCaptureAsync(capture, ct);
        Raise(capture);

        var job = new CaptureJob(capture, config);
        await EnqueueAsync(job, ct);
        return (capture, job.Done.Task);
    }

    private async Task EnqueueAsync(CaptureJob job, CancellationToken ct)
    {
        _jobs[job.Capture.Id] = job;
        await queue.EnqueueAsync(job, ct);
    }

    private async Task<CaptureResult> ResolveStopAsync(Guid captureId, StopResolution resolution, Func<CaptureMessage, Task> apply, CancellationToken ct)
    {
        var capture = await store.GetCaptureAsync(captureId, ct);
        if (capture is null)
        {
            return CaptureResult.NotFound;
        }

        // Asked once: only a stopped capture, and only while the question is open.
        if (capture.State != CaptureState.Stopped || capture.StopResolution is not null)
        {
            return CaptureResult.Conflict(capture);
        }

        await apply(capture);
        capture.StopResolution = resolution;
        await store.SaveCaptureAsync(capture, ct);
        Raise(capture);
        return CaptureResult.Ok(capture);
    }

    private async Task<AiProviderConfig?> ActiveConfigAsync(CancellationToken ct) =>
        await ai.GetActiveAsync(ct) is { } active ? await ai.GetConfigAsync(active.Provider, ct) : null;

    /// <summary>One task from free text: the first line is the title, a ticket key in it links the ticket.</summary>
    public static NewItem PlainTask(string text)
    {
        var lines = text.Trim().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var title = lines.Length == 0 ? text.Trim() : lines[0];
        var details = lines.Length > 1 ? string.Join('\n', lines[1..]) : null;
        if (title.Length > TrackerService.MaxTitleLength)
        {
            details = text.Trim();
            title = title[..(TrackerService.MaxTitleLength - 1)] + "…";
        }

        return new NewItem(title, Details: details);
    }

    private async Task<CaptureMessage?> ChangeActionAsync(Guid captureId, int index, Func<CaptureMessage, AppliedAction, Task<bool>> change, CancellationToken ct)
    {
        var capture = await store.GetCaptureAsync(captureId, ct);
        // A running capture is still being written by the worker; its cards are not actionable until it finishes.
        if (capture is null || capture.State == CaptureState.Running || index < 0 || index >= capture.Actions.Count)
        {
            return null;
        }

        if (!await change(capture, capture.Actions[index]))
        {
            return null;
        }

        await store.SaveCaptureAsync(capture, ct);
        Raise(capture);
        return CaptureCopies.Copy(capture);
    }
}

/// <summary>
/// One capture waiting for the AI, with its own cancellation (v1.11.0). <see cref="Done"/> completes with the final
/// capture, whoever ends the job.
/// </summary>
// DEV NOTE: one CancellationTokenSource per job is Go's `ctx, cancel := context.WithCancel(parent)` per request, or
// one AbortController per fetch in TS. The worker links it with the app's stopping token and the timeout, so any of
// the three ends the provider call. It is never disposed: it has no timer and no parent registration, so there is
// nothing to release, and StopAsync may still call Cancel on a job the worker just finished.
public sealed class CaptureJob(CaptureMessage capture, AiProviderConfig config)
{
    private const int Queued = 0;
    private const int Started = 1;
    private const int Skipped = 2;
    private int _phase = Queued;

    public CaptureMessage Capture { get; } = capture;
    public AiProviderConfig Config { get; } = config;

    /// <summary>Cancelled by <see cref="CaptureService.StopAsync"/>.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    // DEV NOTE: TaskCompletionSource is a promise you resolve by hand (TS: `new Promise((resolve) => …)` with the
    // resolve function kept for later; Go: a result channel of capacity 1). RunContinuationsAsynchronously stops
    // the waiter's code from running inline on the worker's thread when the worker calls SetResult.
    public TaskCompletionSource<CaptureMessage> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The worker takes the job. False when a stop already claimed it.</summary>
    // DEV NOTE: Interlocked.CompareExchange is an atomic compare-and-swap (Go: atomic.CompareAndSwapInt32). Exactly
    // one of TryStart / TrySkip wins, so a queued job is either processed or skipped, never both.
    internal bool TryStart() => Interlocked.CompareExchange(ref _phase, Started, Queued) == Queued;

    /// <summary>A stop claims a job that has not started yet. False when the worker already has it.</summary>
    internal bool TrySkip() => Interlocked.CompareExchange(ref _phase, Skipped, Queued) == Queued;
}

/// <summary>Outcome of a command on one capture (stop, roll back, keep): maps onto 200 / 404 / 409.</summary>
public sealed record CaptureResult(CaptureOutcome Outcome, CaptureMessage? Capture, string? Error = null)
{
    public static readonly CaptureResult NotFound = new(CaptureOutcome.NotFound, null);

    /// <summary>v1.12.0: the request does not fit the capture (wrong number of answers, unknown option): 400.</summary>
    public static CaptureResult Invalid(CaptureMessage capture, string error) => new(CaptureOutcome.Invalid, CaptureCopies.Copy(capture), error);

    public static CaptureResult Ok(CaptureMessage capture) => new(CaptureOutcome.Ok, CaptureCopies.Copy(capture));

    public static CaptureResult Conflict(CaptureMessage capture) => new(CaptureOutcome.Conflict, CaptureCopies.Copy(capture));
}

public enum CaptureOutcome
{
    Ok,
    NotFound,

    /// <summary>The capture is not in a state the command applies to (not running, not stopped, already answered).</summary>
    Conflict,

    /// <summary>v1.12.0: the input does not fit (answers to follow-up questions).</summary>
    Invalid,
}

/// <summary>The queue between the page (or REST call) and <see cref="CaptureWorker"/>.</summary>
// DEV NOTE: Channel<T> is .NET's equivalent of a Go channel: writers `await WriteAsync`, a reader loops with
// `await foreach (var job in reader.ReadAllAsync())` — `for job := range ch`. Unbounded here, because captures are
// typed by a person and cannot pile up faster than they are processed.
public sealed class CaptureQueue
{
    private readonly Channel<CaptureJob> _channel = Channel.CreateUnbounded<CaptureJob>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(CaptureJob job, CancellationToken ct = default) => _channel.Writer.WriteAsync(job, ct);

    public IAsyncEnumerable<CaptureJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Processes queued captures one at a time: calls the model with the tracker functions and streams the answer.</summary>
// DEV NOTE: a BackgroundService is a long-running loop the host starts and stops with the app — a goroutine started
// in main() and stopped through its context. ExecuteAsync's token is cancelled at shutdown.
public sealed class CaptureWorker(
    CaptureQueue queue,
    CaptureService captures,
    TrackerService tracker,
    ITrackerStore store,
    IChatClientFactory factory,
    TimeProvider clock,
    ILogger<CaptureWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.ReadAllAsync(stoppingToken))
        {
            // Stopped while it waited in the queue: StopAsync already finished it.
            if (!job.TryStart())
            {
                continue;
            }

            CaptureMessage result;
            try
            {
                result = await ProcessAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Saving failed (disk full, locked database). Leave the capture failed rather than stuck "running".
                logger.LogError(ex, "Capture {CaptureId} could not be processed", job.Capture.Id);
                job.Capture.State = CaptureState.Failed;
                job.Capture.Error = CaptureError.Provider;
                job.Capture.ErrorText = "The capture could not be saved: " + ex.Message;
                captures.Raise(job.Capture);
                result = job.Capture;
            }

            captures.Finish(job, result);
        }
    }

    /// <summary>One capture, start to end. Public so tests can run it without the background loop.</summary>
    public async Task<CaptureMessage> ProcessAsync(CaptureJob job, CancellationToken stoppingToken)
    {
        var (capture, config) = (job.Capture, job.Config);
        var stop = job.Cancellation.Token;
        var functions = new TrackerFunctions(capture, tracker, () => captures.Raise(capture), stop);
        var open = await tracker.OpenItemsAsync(200, stoppingToken);
        // v1.10.0: today's earlier messages go between the system prompt and the new message, so the model can
        // resolve "it" / "the review". The day is the tracker's day: after midnight the conversation starts empty.
        var today = tracker.Today;
        var day = await store.CapturesAsync(today, stoppingToken);
        var history = ConversationHistory.Build(day, capture, today);
        var number = day.Select(c => c.Id).ToList().IndexOf(capture.Id) is var i and >= 0 ? i : day.Count;
        // v1.12.0: the capture's own exchange so far. A new capture is just its user message; one continued after
        // follow-up questions also carries its earlier calls and the ask_user result with the answers.
        List<ChatMessage> messages =
        [
            new(ChatRole.System, TrackerFunctions.SystemPrompt(open, clock, capture.Source)),
            .. history,
            .. ConversationHistory.Exchange(capture, number),
        ];
        var textBefore = capture.ResponseText;
        var options = new ChatOptions { Tools = functions.Tools(readOnly: capture.Source == CaptureSource.Plan) };

        // A provider call (all rounds of tool calling) that takes longer than this fails as a timeout: 60 s for a
        // cloud API, longer for a local model that may first have to load. v1.11.0: the user's Stop is linked in too.
        // DEV NOTE: CreateLinkedTokenSource is a child context: cancelled when any parent is (app shutdown, Stop), or
        // by its own CancelAfter (Go: context.WithTimeout(parent, d); TS: AbortSignal.any([stop, AbortSignal.timeout(d)])).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, stop);
        timeout.CancelAfter(TimeoutFor(config.Provider));
        try
        {
            // Stopped between TryStart and here (e.g. while the history loaded): don't call the provider at all.
            stop.ThrowIfCancellationRequested();

            // DEV NOTE: the builder wraps the provider's client in middleware, like http.Handler wrappers in Go.
            // UseFunctionInvocation adds the loop "model asks for a function → run it → send the result back → let
            // the model continue" until the model answers with text.
            using var client = factory.Create(config).AsBuilder()
                .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 6)
                .Build();

            await foreach (var update in client.GetStreamingResponseAsync(messages, options, timeout.Token))
            {
                if (!string.IsNullOrEmpty(update.Text))
                {
                    capture.ResponseText += update.Text;
                    captures.Raise(capture);
                }
            }

            if (functions.Asked is not null)
            {
                // v1.12.0: the model called ask_user, which ended its turn. The capture waits for the answers; text
                // it wrote around the call would only repeat the questions the card shows.
                capture.ResponseText = textBefore;
                capture.State = CaptureState.Waiting;
            }
            else
            {
                capture.ResponseText = capture.ResponseText?.Trim();
                capture.State = CaptureState.Completed;
            }
        }
        catch (Exception) when (stop.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            // v1.11.0: the user stopped it. Whatever the exception (OperationCanceledException, or an HTTP error
            // wrapping the aborted request), it is a stop, not a failure: no automatic rollback; the user decides.
            logger.LogInformation("Capture {CaptureId} stopped by the user", capture.Id);
            CaptureService.MarkStopped(capture);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            var failure = AiFailure.From(ex, timedOut: ex is OperationCanceledException && timeout.IsCancellationRequested, config.Provider);
            logger.LogWarning("Capture {CaptureId} failed: {Error}", capture.Id, failure.Message);
            await RollBackAsync(capture);
            capture.State = CaptureState.Failed;
            capture.Error = failure.Kind;
            capture.ErrorText = failure.Message;
            capture.RetryAfterSeconds = failure.RetryAfterSeconds;
        }

        await store.SaveCaptureAsync(capture, CancellationToken.None);
        captures.Raise(capture);
        return capture;
    }

    /// <summary>The provider call's time limit. Settable so tests can check the timeout path without waiting 60 s.</summary>
    internal Func<AiProvider, TimeSpan> TimeoutFor { get; set; } = AiProviders.Timeout;

    /// <summary>"Your text is kept — nothing was changed": undo whatever was applied before the failure, newest first.</summary>
    private async Task RollBackAsync(CaptureMessage capture)
    {
        foreach (var action in capture.Actions.Where(a => a is { State: ActionState.Applied, UndoneUtc: null, ItemId: not null }).Reverse())
        {
            await tracker.RestoreAsync(action.ItemId!.Value, ItemSnapshots.Read(action.BeforeJson), CancellationToken.None);
        }

        capture.Actions.Clear();
        capture.ResponseText = null;
    }
}
