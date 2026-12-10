using System.Diagnostics;
using DevTools.AI;
using DevTools.AI.Voice;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.Core.Tracker;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Tools.Tracker;

/// <summary>Tabs of the tracker page.</summary>
public enum TrackerTab
{
    Today,
    Pending,
    History,
    Standup,

    /// <summary>v1.15.0: the week's time report; only while time tracking is on.</summary>
    Time,
}

/// <summary>v1.15.0: the open Edit time popover: the item, the day being edited, that day's time and where it sits.</summary>
public sealed record TimeEditTarget(Item Item, DateOnly Day, ItemTime Time, PopoverAnchor? Anchor);

/// <summary>v1.12.0: the question being asked: its capture, round (0-based), the round's questions and the current index.</summary>
public sealed record OpenQuestion(CaptureMessage Capture, int Round, FollowUpRound Questions, int Index)
{
    public FollowUpQuestion Current => Questions.Questions[Index];

    public int Count => Questions.Questions.Count;
}

/// <summary>History's date range.</summary>
public enum HistoryRange
{
    Last14Days,
    ThisMonth,
    All,
}

/// <summary>
/// The Daily Tracker page: holds the state of every tab and does every change. The child components (views, the
/// Assistant panel and its composer, rows) receive this page as a cascading value and call its methods.
/// </summary>
// DEV NOTE: passing the parent down as a [CascadingParameter] is Blazor's "context" pattern — React's
// <TrackerContext.Provider value={page}>. The page stays the single owner of state; children only render and call.
public sealed partial class TrackerPage : IAsyncDisposable
{
    public const string ToolId = "tracker";

    [Inject] private TrackerService Tracker { get; set; } = default!;
    [Inject] private CaptureService Captures { get; set; } = default!;
    [Inject] private AiSettings Ai { get; set; } = default!;
    [Inject] private IVoice Voice { get; set; } = default!;
    [Inject] private TrackerInterop Js { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private ShellCommands Commands { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private bool _loaded;

    // ---- state read by the child components ----------------------------------------------------------------

    public TrackerTab Tab { get; private set; } = TrackerTab.Today;
    public DateOnly Today { get; private set; }
    public IReadOnlyList<Item> Items { get; private set; } = [];
    public IReadOnlyList<Item> Pending { get; private set; } = [];
    public IReadOnlyList<CaptureMessage> CaptureList { get; private set; } = [];
    public AiProviderStatus? ActiveAi { get; private set; }
    public TodayGrouping Grouping { get; private set; } = TodayGrouping.ByStatus;
    public bool HideDone { get; private set; }
    public Guid? SelectedId { get; private set; }
    public Guid? EditingId { get; private set; }
    public bool QuickAddOpen { get; private set; }
    public DateTime? LastSavedUtc { get; private set; }

    /// <summary>The Assistant drawer is open (only visible at 860 px and below; the wide layout always shows the panel).</summary>
    public bool AssistantOpen { get; private set; }

    /// <summary>The composer inside the Assistant panel; it registers itself when it starts.</summary>
    // DEV NOTE: a component deeper in the tree can't be captured with @ref from here (the panel renders it), so the
    // composer hands itself to the page — like a React child calling a ref callback it got through context.
    public CaptureBar? Composer { get; internal set; }

    /// <summary>v1.12.0: the open question card, so the composer's ↑ can move focus into its options.</summary>
    public QuestionCard? Question { get; internal set; }

    /// <summary>The row being dragged (Blazor's drag events do not carry data to .NET).</summary>
    public Guid? DraggingId { get; set; }

    /// <summary>Items touched by the latest AI response: their rows flash briefly.</summary>
    public IReadOnlySet<Guid> Flash => _flash;

    public KeyPlatform Platform => Shell.Platform;
    public TimeProvider Clock => Tracker.Clock;
    public bool IsDesktop => App.Channel == AppChannel.Desktop;

    public bool AiReady => ActiveAi is not null;
    public string AiLabel => ActiveAi is { } a ? $"{AiProviders.Name(a.Provider)} · {a.Model}" : "No AI provider";
    public bool LastCaptureFailed => CaptureList.LastOrDefault() is { State: CaptureState.Failed };

    /// <summary>v1.11.0: a reply is queued or running; the composer shows Stop instead of Send.</summary>
    public bool ReplyRunning => CaptureList.Any(c => c.State == CaptureState.Running);

    /// <summary>
    /// v1.12.0: the capture whose follow-up questions wait for the user, the open round and the question being
    /// asked (answers already given in this round are kept on the page until the last one is sent).
    /// </summary>
    public OpenQuestion? WaitingQuestion
    {
        get
        {
            if (CaptureList.LastOrDefault(c => c.State == CaptureState.Waiting) is not { } capture)
            {
                return null;
            }

            var rounds = FollowUps.Rounds(capture);
            if (rounds is not [.., { IsAnswered: false } round])
            {
                return null;
            }

            var given = DraftAnswers(capture, rounds.Count - 1);
            return new OpenQuestion(capture, rounds.Count - 1, round, Math.Min(given.Count, round.Questions.Count - 1));
        }
    }

    /// <summary>A question waits: the composer answers it, Esc cancels, the floating button shows its dot.</summary>
    public bool QuestionWaiting => WaitingQuestion is not null;

    /// <summary>The provider of the reply being written ("Claude is working…").</summary>
    public string? RunningProvider => CaptureList.LastOrDefault(c => c.State == CaptureState.Running)?.Provider;

    // "Stop the Assistant's reply" is in the palette only while there is something to stop; v1.15.0: the time actions
    // only while time tracking is on.
    private IReadOnlyList<PageAction> VisibleActions =>
        [.. _actions.Where(a => (ReplyRunning || a.Action.Id != TrackerTool.StopReply) &&
                                (TimeTrackingOn || a.Action.Id is not (TrackerTool.ShowTime or TrackerTool.EditTime)))];

    public HistoryRange Range { get; private set; } = HistoryRange.Last14Days;
    public string HistorySearch { get; private set; } = "";
    public IReadOnlyList<HistoryDay> History { get; private set; } = [];

    // ---- time tracking (v1.15.0) ----

    /// <summary>Settings → Time tracking. Off: no chips, no Time tab, no Edit time.</summary>
    public bool TimeTrackingOn { get; private set; }

    /// <summary>Today's items' time (today and total), by item id; items without time are missing.</summary>
    public IReadOnlyDictionary<Guid, ItemTime> Times { get; private set; } = new Dictionary<Guid, ItemTime>();

    /// <summary>Everything tracked today ("· 4h 12m tracked" in the heading).</summary>
    public TimeSpan TrackedToday { get; private set; }

    /// <summary>Monday of the week the Time tab shows.</summary>
    public DateOnly ReportWeek { get; private set; }

    public TimeReport? Report { get; private set; }

    public TimeEditTarget? TimeEdit { get; private set; }

    public ItemTime TimeOf(Guid id) => Times.TryGetValue(id, out var time) ? time : ItemTime.None;

    public string StandupText { get; private set; } = "";
    public DateTime? StandupGeneratedUtc { get; private set; }

    private readonly HashSet<Guid> _flash = [];

    public int DoneCount => Items.Count(i => i.Status == ItemStatus.Done);

    public IReadOnlyList<ItemGroup> Groups => TrackerViews.Group(Items, Grouping);

    /// <summary>Rows in the order shown, for J/K and selection.</summary>
    public IReadOnlyList<Item> VisibleRows => Tab switch
    {
        TrackerTab.Today => Groups.Where(g => !(HideDone && g.Status == ItemStatus.Done)).SelectMany(g => g.Items).ToList(),
        TrackerTab.Pending => Pending,
        _ => [],
    };

    // ---- lifecycle ---------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        Tab = await State.GetAsync<TrackerTab?>(ToolId, "tab") ?? TrackerTab.Today;
        Grouping = await State.GetAsync<TodayGrouping?>(ToolId, "grouping") ?? TodayGrouping.ByStatus;
        HideDone = await State.GetAsync<bool?>(ToolId, "hideDone") ?? false;
        Range = await State.GetAsync<HistoryRange?>(ToolId, "historyRange") ?? HistoryRange.Last14Days;

        await ReloadAsync();
        _loaded = true;

        Tracker.Changed += OnItemsChanged;
        Tracker.TimeTrackingChanged += OnTimeTrackingChanged;
        Captures.Updated += OnCaptureUpdated;
        Ai.Changed += OnAiChanged;
        StartMinuteTimer();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusComposerAfterRender)
        {
            _focusComposerAfterRender = false;
            await Js.FocusComposerAsync();
        }

        if (firstRender)
        {
            // Spike 3's decision: load the Whisper model in the background when the capture bar first appears.
            if (await Voice.SelectedInstalledAsync())
            {
                _ = Voice.PrepareAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Tracker.Changed -= OnItemsChanged;
        Tracker.TimeTrackingChanged -= OnTimeTrackingChanged;
        Captures.Updated -= OnCaptureUpdated;
        Ai.Changed -= OnAiChanged;
        _flashTimer?.Dispose();
        _minuteTimer?.Dispose();
        await Task.CompletedTask;
    }

    /// <summary>Reloads everything the page shows. Cheap: a few small queries on a local file.</summary>
    public async Task ReloadAsync()
    {
        Today = Tracker.Today;
        ReportWeek = TimeMath.WeekStart(Today);
        Items = await Tracker.DayAsync(Today);
        Pending = await Tracker.PendingAsync();
        await LoadTimesAsync();
        CaptureList = await Captures.CapturesAsync(Today);
        ActiveAi = await Ai.GetActiveAsync();
        if (Tab == TrackerTab.History)
        {
            await LoadHistoryAsync();
        }

        if (Tab == TrackerTab.Standup && StandupGeneratedUtc is null)
        {
            await GenerateStandupAsync();
        }
    }

    // Raised by TrackerService on any thread, for changes from this tab, other tabs or the REST API.
    private void OnItemsChanged(IReadOnlyCollection<Guid> ids) => _ = InvokeAsync(async () =>
    {
        LastSavedUtc = Clock.GetUtcNow().UtcDateTime;
        Items = await Tracker.DayAsync(Tracker.Today);
        Pending = await Tracker.PendingAsync();
        await LoadTimesAsync();
        if (Tab == TrackerTab.History)
        {
            await LoadHistoryAsync();
        }

        StateHasChanged();
    });

    private void OnCaptureUpdated(CaptureMessage capture) => _ = InvokeAsync(() =>
    {
        if (capture.Day != Today)
        {
            return;
        }

        var list = CaptureList.ToList();
        var index = list.FindIndex(c => c.Id == capture.Id);
        if (index >= 0)
        {
            list[index] = capture;
        }
        else
        {
            list.Add(capture);
        }

        CaptureList = list;
        if (capture.State != CaptureState.Running)
        {
            FlashItems(capture.Actions.Where(a => a.State == ActionState.Applied && a.UndoneUtc is null && a.ItemId is not null).Select(a => a.ItemId!.Value));
        }

        StateHasChanged();
    });

    private void OnAiChanged() => _ = InvokeAsync(async () =>
    {
        ActiveAi = await Ai.GetActiveAsync();
        StateHasChanged();
    });

    // ---- tabs and options --------------------------------------------------------------------------------------

    public async Task ShowTabAsync(TrackerTab tab)
    {
        Tab = tab;
        SelectedId = null;
        EditingId = null;
        await State.SetAsync(ToolId, "tab", tab);
        if (tab == TrackerTab.History)
        {
            await LoadHistoryAsync();
        }

        if (tab == TrackerTab.Standup)
        {
            await GenerateStandupAsync();
        }

        TimeEdit = null;
        if (tab == TrackerTab.Time)
        {
            await LoadReportAsync();
        }

        StateHasChanged();
    }

    public async Task SetGroupingAsync(TodayGrouping grouping)
    {
        Grouping = grouping;
        await State.SetAsync(ToolId, "grouping", grouping);
    }

    public async Task ToggleHideDoneAsync()
    {
        HideDone = !HideDone;
        await State.SetAsync(ToolId, "hideDone", HideDone);
    }

    public void Select(Guid? id) => SelectedId = id;

    public void OpenSettings(string section) => Shell.Open(ShellOverlay.Settings, section);

    // ---- Assistant panel / drawer -----------------------------------------------------------------------------

    /// <summary>
    /// "/" and the palette: focus the composer. In the narrow layout the drawer opens first; the focus waits for
    /// that render, so the text box exists in its open position.
    /// </summary>
    public async Task FocusComposerAsync()
    {
        if (!AssistantOpen && await Js.IsNarrowAsync())
        {
            OpenAssistantAndFocus();
            return;
        }

        await Js.FocusComposerAsync();
    }

    /// <summary>Mod+J: shows or hides the drawer when narrow; with the panel always visible it focuses the composer.</summary>
    public async Task ToggleAssistantShortcutAsync()
    {
        if (!await Js.IsNarrowAsync())
        {
            await Js.FocusComposerAsync();
            return;
        }

        ToggleAssistant();
    }

    /// <summary>The floating Assistant button (narrow only), and Mod+J when narrow.</summary>
    public void ToggleAssistant()
    {
        if (AssistantOpen)
        {
            CloseAssistant();
            return;
        }

        OpenAssistantAndFocus();
    }

    // The closed drawer is visibility: hidden, and a hidden element can't take focus. The focus call must reach the
    // browser after the render that opens it, so it waits for OnAfterRenderAsync.
    // DEV NOTE: StateHasChanged only queues a render; the diff is sent when the event handler yields. A JS call made
    // right after it would overtake the render (React: focusing before the commit, instead of in useEffect).
    private bool _focusComposerAfterRender;

    private void OpenAssistantAndFocus()
    {
        AssistantOpen = true;
        _focusComposerAfterRender = true;
        StateHasChanged();
    }

    /// <summary>The × in the drawer's head, and Esc while the drawer is open.</summary>
    public void CloseAssistant()
    {
        AssistantOpen = false;
        StateHasChanged();
    }

    // ---- captures --------------------------------------------------------------------------------------------

    /// <summary>Sends text from the composer. Returns true when it was accepted (the composer then clears).</summary>
    public async Task<bool> SendCaptureAsync(string text, CaptureSource source)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            var capture = await Captures.SubmitAsync(text, source);
            if (capture.Provider is null && capture.Actions.FirstOrDefault() is { ItemId: { } id })
            {
                // AI is off: the text became a plain task. Offer Undo like any other change.
                FlashItems([id]);
                Toasts.Show("Added as a plain task — AI is off", "plus", undo: () => Tracker.RestoreAsync(id, null));
            }

            return true;
        }
        catch (ArgumentException ex)
        {
            Toasts.Show(ex.Message, "alert-circle");
            return false;
        }
    }

    public async Task PlanDayAsync()
    {
        if (!AiReady)
        {
            OpenSettings("ai");
            return;
        }

        await ShowTabAsync(TrackerTab.Today);
        await Captures.SubmitAsync("", CaptureSource.Plan);
    }

    public Task RetryAsync(CaptureMessage capture) => Captures.RetryAsync(capture.Id);

    // ---- follow-up questions (v1.12.0) -------------------------------------------------------------------------

    // Answers to the open round given so far. They go to the server together, after the last question.
    // DEV NOTE: a nullable value tuple — a small anonymous struct (Go: a struct literal with named fields), no class needed.
    private (Guid Capture, int Round, List<FollowUpAnswer> Answers)? _draft;

    /// <summary>Answers already given in round <paramref name="round"/> of the capture, before they are sent.</summary>
    public IReadOnlyList<FollowUpAnswer> DraftAnswers(CaptureMessage capture, int round) =>
        _draft is { } d && d.Capture == capture.Id && d.Round == round ? d.Answers : [];

    /// <summary>
    /// An option click, a typed answer (the composer's Send) or Skip. The next question follows; after the last one
    /// the answers go to <see cref="CaptureService.AnswerAsync"/> and the same capture continues.
    /// </summary>
    public async Task AnswerQuestionAsync(FollowUpAnswer answer)
    {
        if (WaitingQuestion is not { } open)
        {
            return;
        }

        var answers = DraftAnswers(open.Capture, open.Round).Append(answer).ToList();
        _focusComposerAfterRender = true;
        if (answers.Count < open.Questions.Questions.Count)
        {
            _draft = (open.Capture.Id, open.Round, answers);
            StateHasChanged();
            return;
        }

        _draft = null;
        var result = await Captures.AnswerAsync(open.Capture.Id, answers);
        if (result.Outcome != CaptureOutcome.Ok)
        {
            Toasts.Show(result.Error ?? "These questions were already answered or cancelled", "alert-circle");
        }

        StateHasChanged();
    }

    /// <summary>
    /// Esc (or the composer's "Esc cancel") while a question waits: the capture ends Stopped with nothing more
    /// changed, and its text comes back to the composer.
    /// </summary>
    public async Task CancelQuestionsAsync()
    {
        if (WaitingQuestion is not { } open)
        {
            return;
        }

        _draft = null;
        var result = await Captures.StopAsync(open.Capture.Id);
        if (result is { Outcome: CaptureOutcome.Ok, Capture: { } stopped })
        {
            // The composer held an answer, not a new message: the original text replaces it.
            Composer?.PutBack(stopped, replaceDraft: true);
            var applied = stopped.Actions.Any(a => a is { State: ActionState.Applied, UndoneUtc: null });
            Toasts.Show(applied ? "Questions cancelled" : "Questions cancelled — nothing was changed", "x");
        }
    }

    /// <summary>
    /// v1.11.0: Esc, the Stop button or the palette. Stops the newest running reply (a message still queued behind
    /// another one first); press again for the next. Its text goes back into the composer unless a draft is there.
    /// </summary>
    public async Task StopReplyAsync()
    {
        if (CaptureList.LastOrDefault(c => c.State == CaptureState.Running) is not { } running)
        {
            // v1.12.0: the same Esc cancels follow-up questions waiting for an answer.
            await CancelQuestionsAsync();
            return;
        }

        var result = await Captures.StopAsync(running.Id);
        if (result is { Outcome: CaptureOutcome.Ok, Capture: { } stopped })
        {
            Composer?.PutBack(stopped);
        }
    }

    /// <summary>The stop card's buttons. No toast: the card itself turns into the confirmation.</summary>
    public Task RollBackStoppedAsync(CaptureMessage capture) => Captures.RollBackStoppedAsync(capture.Id);

    public Task KeepStoppedAsync(CaptureMessage capture) => Captures.KeepStoppedAsync(capture.Id);

    public async Task SavePlainTaskAsync(CaptureMessage capture)
    {
        var change = await Captures.SavePlainTaskAsync(capture.Text);
        FlashItems([change.After.Id]);
        Toasts.Show("Saved as a plain task", "plus", undo: () => Tracker.RestoreAsync(change.After.Id, null));
    }

    public async Task UndoActionAsync(CaptureMessage capture, AppliedAction action)
    {
        if (await Captures.UndoAsync(capture.Id, action.Index) is not null)
        {
            Toasts.Show($"Undid {action.FunctionName}", "undo");
        }
    }

    public async Task RedoActionAsync(CaptureMessage capture, AppliedAction action)
    {
        if (await Captures.RedoAsync(capture.Id, action.Index) is not null)
        {
            Toasts.Show("Re-applied", "refresh");
        }
    }

    public async Task ConfirmDeleteAsync(CaptureMessage capture, AppliedAction action, bool delete)
    {
        if (await Captures.ConfirmDeleteAsync(capture.Id, action.Index, delete) is { } updated && delete)
        {
            var title = ItemSnapshots.Read(action.BeforeJson)?.Title ?? "item";
            Toasts.Show($"Deleted “{title}”", "trash", undo: () => Captures.UndoAsync(updated.Id, action.Index));
        }
    }

    /// <summary>Mod+Z: undo the newest applied AI action of today.</summary>
    public async Task UndoLastAiAsync()
    {
        if (await Captures.LastUndoableAsync(Today) is { } last)
        {
            await Captures.UndoAsync(last.Capture.Id, last.Action.Index);
            Toasts.Show($"Undid: {last.Action.FunctionName} “{ItemSnapshots.Read(last.Action.AfterJson ?? last.Action.BeforeJson)?.Title}”", "undo");
        }
        else
        {
            Toasts.Show("No AI action to undo today", "info");
        }
    }

    // ---- item changes ----------------------------------------------------------------------------------------

    public async Task CycleStatusAsync(Item item) => await SetStatusAsync(item, TrackerViews.Cycle(item.Status));

    public async Task SetStatusAsync(Item item, ItemStatus status)
    {
        if (item.Status == status)
        {
            return;
        }

        var change = await Tracker.SetStatusAsync(item.Id, status);

        // v1.15.0: the challenge. Marking an item with an estimate Done says how it went; nothing for the others.
        if (status == ItemStatus.Done && TimeTrackingOn && change.After.EstimateMinutes is { } estimate)
        {
            var times = await Tracker.ItemTimesAsync([item.Id], Today);
            var total = times.TryGetValue(item.Id, out var time) ? time.Total : TimeSpan.Zero;
            if (TimeMath.Done(total, estimate) is { } result)
            {
                Toasts.Show(result.Message, result.Beaten ? "check-circle" : "check", undo: () => Tracker.RestoreAsync(item.Id, change.Before),
                    highlight: result.Highlight, tone: result.Beaten ? "ok" : "neutral");
            }
        }
    }

    public async Task SaveEditAsync(Item item, ItemPatch patch)
    {
        await Tracker.UpdateAsync(item.Id, patch);
        EditingId = null;
    }

    public void StartEdit(Guid id)
    {
        SelectedId = id;
        EditingId = id;
    }

    public void CancelEdit() => EditingId = null;

    public void OpenQuickAdd()
    {
        QuickAddOpen = true;
        Tab = TrackerTab.Today;
    }

    public void CloseQuickAdd() => QuickAddOpen = false;

    public async Task QuickAddAsync(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var change = await Tracker.CreateAsync(new NewItem(title));
        SelectedId = change.After.Id;
        FlashItems([change.After.Id]);
    }

    public async Task MoveToTodayAsync(Item item)
    {
        await Tracker.MoveAsync(item.Id, Today);
        Toasts.Show($"Moved “{item.Title}” to today", "arrow-right", undo: () => Tracker.RestoreAsync(item.Id, item));
    }

    public async Task MoveAllToTodayAsync(IReadOnlyList<Item> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        var snapshots = items.Select(i => i.Clone()).ToList();
        await Tracker.MoveAllAsync(items.Select(i => i.Id), Today);
        Toasts.Show($"Moved {items.Count} {(items.Count == 1 ? "item" : "items")} to today", "arrow-right", undo: async () =>
        {
            foreach (var snapshot in snapshots)
            {
                await Tracker.RestoreAsync(snapshot.Id, snapshot);
            }
        });
    }

    /// <summary>Drop (soft delete) after the row's own confirm step; Undo brings it back.</summary>
    public async Task DropAsync(Item item)
    {
        var change = await Tracker.DeleteAsync(item.Id);
        Toasts.Show($"Dropped “{item.Title}”", "trash", undo: () => Tracker.RestoreAsync(item.Id, change.Before));
    }

    public async Task CarryToTomorrowAsync(Item item)
    {
        await Tracker.MoveAsync(item.Id, Today.AddDays(1));
        Toasts.Show($"Carried “{item.Title}” to tomorrow", "carry", undo: () => Tracker.RestoreAsync(item.Id, item));
    }

    /// <summary>Drag and drop within a group: puts <paramref name="dragged"/> before <paramref name="target"/>.</summary>
    public async Task DropOnAsync(Guid dragged, Guid target)
    {
        var group = Groups.FirstOrDefault(g => g.Items.Any(i => i.Id == target));
        if (dragged == target || group is null || group.Items.All(i => i.Id != dragged))
        {
            return;
        }

        var ids = group.Items.Select(i => i.Id).ToList();
        var from = ids.IndexOf(dragged);
        var to = ids.IndexOf(target);
        ids.RemoveAt(from);
        ids.Insert(to, dragged);
        await Tracker.ReorderAsync(ids);
    }

    /// <summary>Alt+Shift+↑/↓: move the selected item one place within its group.</summary>
    public async Task MoveSelectedAsync(int delta)
    {
        if (Tab != TrackerTab.Today || SelectedId is not { } id)
        {
            return;
        }

        var group = Groups.FirstOrDefault(g => g.Items.Any(i => i.Id == id));
        if (group is null)
        {
            return;
        }

        var ids = group.Items.Select(i => i.Id).ToList();
        var from = ids.IndexOf(id);
        var to = Math.Clamp(from + delta, 0, ids.Count - 1);
        if (from == to)
        {
            return;
        }

        ids.RemoveAt(from);
        ids.Insert(to, id);
        await Tracker.ReorderAsync(ids);
        await Js.ScrollIntoViewAsync($"[data-item='{id}']");
    }

    /// <summary>Opens a ticket URL. In the desktop window a link would replace the app's page, so the server opens it.</summary>
    public void OpenTicket(string url)
    {
        if (IsDesktop && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true })?.Dispose();
        }
    }

    // ---- history and stand-up ----------------------------------------------------------------------------------

    public async Task SetHistorySearchAsync(string search)
    {
        HistorySearch = search;
        await LoadHistoryAsync();
    }

    public async Task SetRangeAsync(HistoryRange range)
    {
        Range = range;
        await State.SetAsync(ToolId, "historyRange", range);
        await LoadHistoryAsync();
    }

    private async Task LoadHistoryAsync()
    {
        DateOnly? from = Range switch
        {
            HistoryRange.Last14Days => Today.AddDays(-14),
            HistoryRange.ThisMonth => new DateOnly(Today.Year, Today.Month, 1),
            _ => null,
        };
        var items = await Tracker.QueryAsync(new ItemQuery(From: from));
        History = TrackerViews.History(items, Today, HistorySearch);
    }

    public async Task GenerateStandupAsync()
    {
        var from = TrackerDays.PreviousWorkday(Today).AddDays(-30);
        var items = await Tracker.QueryAsync(new ItemQuery(From: from));
        StandupText = TrackerViews.BuildStandup(items, Today).ToMarkdown();
        StandupGeneratedUtc = Clock.GetUtcNow().UtcDateTime;
    }

    public void EditStandup(string text) => StandupText = text;

    public async Task CopyStandupAsync(bool slack)
    {
        var text = slack ? Standup.Parse(StandupText, Today, TrackerDays.PreviousWorkday(Today)).ToSlack() : StandupText;
        Toasts.Show(await Js.CopyAsync(text) ? (slack ? "Copied for Slack" : "Copied as Markdown") : "Copy failed — select the text and copy it", "copy");
    }

    // ---- keyboard actions --------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        // DEV NOTE: a switch expression maps each action id to its handler. EventCallback.Factory.Create ties the
        // handler to this component, so the page re-renders after a shortcut or palette run.
        Func<Task> Handler(string id) => id switch
        {
            TrackerTool.FocusCapture => FocusComposerAsync,
            TrackerTool.SendCapture => () => Composer?.SendAsync() ?? Task.CompletedTask,
            TrackerTool.StopReply => StopReplyAsync,
            TrackerTool.Talk => () => Composer?.StartRecordingAsync() ?? Task.CompletedTask,
            TrackerTool.ToggleAssistant => ToggleAssistantShortcutAsync,
            TrackerTool.NewTask => NewTaskAsync,
            TrackerTool.UndoAi => UndoLastAiAsync,
            TrackerTool.PlanDay => PlanDayAsync,
            TrackerTool.ShowToday => () => ShowTabAsync(TrackerTab.Today),
            TrackerTool.ShowPending => () => ShowTabAsync(TrackerTab.Pending),
            TrackerTool.ShowHistory => () => ShowTabAsync(TrackerTab.History),
            TrackerTool.Standup => () => ShowTabAsync(TrackerTab.Standup),
            TrackerTool.MarkDone => () => OnSelectedAsync(i => SetStatusAsync(i, ItemStatus.Done)),
            TrackerTool.AddKey => () =>
            {
                OpenSettings("ai");
                return Task.CompletedTask;
            }
            ,
            TrackerTool.Next => () => MoveSelectionAsync(1),
            TrackerTool.Previous => () => MoveSelectionAsync(-1),
            TrackerTool.StatusTodo => () => OnSelectedAsync(i => SetStatusAsync(i, ItemStatus.Todo)),
            TrackerTool.StatusDoing => () => OnSelectedAsync(i => SetStatusAsync(i, ItemStatus.Doing)),
            TrackerTool.StatusBlocked => () => OnSelectedAsync(i => SetStatusAsync(i, ItemStatus.Blocked)),
            TrackerTool.Edit => () => OnSelectedAsync(i =>
            {
                StartEdit(i.Id);
                return Task.CompletedTask;
            }),
            TrackerTool.MoveUp => () => MoveSelectedAsync(-1),
            TrackerTool.MoveDown => () => MoveSelectedAsync(1),
            TrackerTool.CarryTomorrow => () => OnSelectedAsync(CarryToTomorrowAsync),
            TrackerTool.ShowTime => () => TimeTrackingOn ? ShowTabAsync(TrackerTab.Time) : Task.CompletedTask,
            TrackerTool.EditTime => EditSelectedTimeAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    private async Task NewTaskAsync()
    {
        if (Tab != TrackerTab.Today)
        {
            await ShowTabAsync(TrackerTab.Today);
        }

        OpenQuickAdd();
        StateHasChanged();
        _focusQuickAdd = true;
    }

    private bool _focusQuickAdd;

    /// <summary>Called by the quick-add row after it rendered, to focus its input once.</summary>
    public bool TakeQuickAddFocus()
    {
        var focus = _focusQuickAdd;
        _focusQuickAdd = false;
        return focus;
    }

    private async Task MoveSelectionAsync(int delta)
    {
        var rows = VisibleRows;
        if (rows.Count == 0)
        {
            return;
        }

        var index = SelectedId is { } id ? rows.ToList().FindIndex(i => i.Id == id) : -1;
        index = index < 0 ? (delta > 0 ? 0 : rows.Count - 1) : Math.Clamp(index + delta, 0, rows.Count - 1);
        SelectedId = rows[index].Id;
        StateHasChanged();
        await Js.ScrollIntoViewAsync($"[data-item='{SelectedId}']");
    }

    private Task OnSelectedAsync(Func<Item, Task> action) =>
        VisibleRows.FirstOrDefault(i => i.Id == SelectedId) is { } item ? action(item) : Task.CompletedTask;

    // ---- time tracking (v1.15.0) -------------------------------------------------------------------------------

    /// <summary>Width of the Edit time popover, for placing it under its chip or cell.</summary>
    public const int TimePopoverWidth = 300;

    private Timer? _minuteTimer;

    private async Task LoadTimesAsync()
    {
        TimeTrackingOn = await Tracker.TimeTrackingOnAsync();
        if (!TimeTrackingOn)
        {
            Times = new Dictionary<Guid, ItemTime>();
            TrackedToday = TimeSpan.Zero;
            Report = null;
            TimeEdit = null;
            if (Tab == TrackerTab.Time)
            {
                Tab = TrackerTab.Today;
            }

            return;
        }

        Times = await Tracker.ItemTimesAsync([.. Items.Where(i => i.Kind != ItemKind.Note).Select(i => i.Id)], Today);
        TrackedToday = await Tracker.TrackedOnAsync(Today);
        if (Tab == TrackerTab.Time)
        {
            await LoadReportAsync();
        }

        if (TimeEdit is { } edit && !_editingTime)
        {
            // Keep the open popover's numbers current (the clock ticks, another tab changed it).
            var time = (await Tracker.ItemTimesAsync([edit.Item.Id], edit.Day)).GetValueOrDefault(edit.Item.Id) ?? ItemTime.None;
            TimeEdit = edit with { Time = time };
        }
    }

    private void OnTimeTrackingChanged(bool on) => _ = InvokeAsync(async () =>
    {
        await LoadTimesAsync();
        StateHasChanged();
    });

    // Chips count whole minutes, so the page refreshes once a minute, just after the minute turns. The same tick
    // notices a new day (the heading, Today's list and the carried Doing items follow).
    private void StartMinuteTimer()
    {
        var now = Clock.GetUtcNow();
        var toNextMinute = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(200);
        _minuteTimer = new Timer(_ => InvokeAsync(async () =>
        {
            if (Tracker.Today != Today)
            {
                await ReloadAsync();
            }
            else if (TimeTrackingOn)
            {
                await LoadTimesAsync();
            }
            else
            {
                return;
            }

            StateHasChanged();
        }), null, toNextMinute, TimeSpan.FromMinutes(1));
    }

    public async Task LoadReportAsync() => Report = await Tracker.WeekReportAsync(ReportWeek);

    /// <summary>‹ / › and "This week" on the Time tab.</summary>
    public async Task ShowWeekAsync(int weeks)
    {
        ReportWeek = weeks == 0 ? TimeMath.WeekStart(Today) : ReportWeek.AddDays(7 * weeks);
        TimeEdit = null;
        await LoadReportAsync();
        StateHasChanged();
    }

    public bool IsThisWeek => ReportWeek == TimeMath.WeekStart(Today);

    /// <summary>
    /// Opens Edit time for <paramref name="item"/> on <paramref name="day"/> (a chip: today; a report cell: that day),
    /// placed under the element <paramref name="anchorSelector"/> names.
    /// </summary>
    public async Task OpenTimeEditAsync(Item item, DateOnly day, string anchorSelector)
    {
        if (!TimeTrackingOn || item.Kind == ItemKind.Note)
        {
            return;
        }

        var time = (await Tracker.ItemTimesAsync([item.Id], day)).GetValueOrDefault(item.Id) ?? ItemTime.None;
        var anchor = await Js.PopoverAnchorAsync(anchorSelector, TimePopoverWidth);
        SelectedId = Tab == TrackerTab.Today ? item.Id : SelectedId;
        TimeEdit = new TimeEditTarget(item, day, time, anchor);
        StateHasChanged();
    }

    public void CloseTimeEdit()
    {
        TimeEdit = null;
        StateHasChanged();
    }

    // Set while a save runs, so a refresh in between does not replace the popover being closed.
    private bool _editingTime;

    /// <summary>
    /// The popover's Save: records a correction for the day (sessions are not rewritten) and changes the estimate.
    /// One Undo takes both back.
    /// </summary>
    public async Task SaveTimeAsync(Item item, DateOnly day, int minutes, int? estimate)
    {
        _editingTime = true;
        try
        {
            TimeEdit = null;
            var correction = await Tracker.SetTimeAsync(item.Id, day, minutes);
            ItemChange? estimateChange = null;
            if (item.EstimateMinutes != estimate)
            {
                estimateChange = await Tracker.UpdateAsync(item.Id, new ItemPatch(EstimateMinutes: estimate ?? 0));
            }

            if (correction is null && estimateChange is null)
            {
                return;
            }

            var message = correction is not null || estimateChange is null
                ? $"Time on “{item.Title}” set to {TimeFormat.Minutes(minutes)}"
                : estimate is { } e ? $"Estimate for “{item.Title}” set to {TimeFormat.Minutes(e)}" : $"Estimate for “{item.Title}” removed";
            Toasts.Show(message, "clock", undo: async () =>
            {
                if (correction is not null)
                {
                    await Tracker.RemoveCorrectionAsync(correction);
                }

                if (estimateChange is { Before: { } before })
                {
                    // Only the estimate goes back: a status change made since stays.
                    await Tracker.UpdateAsync(item.Id, new ItemPatch(EstimateMinutes: before.EstimateMinutes ?? 0));
                }
            });
        }
        finally
        {
            _editingTime = false;
        }

        StateHasChanged();
    }

    // T (and the palette): Edit time of the selected row on Today.
    private async Task EditSelectedTimeAsync()
    {
        if (!TimeTrackingOn || Tab != TrackerTab.Today || await Js.WasGoToTodayAsync())
        {
            return;
        }

        if (VisibleRows.FirstOrDefault(i => i.Id == SelectedId) is { } item && item.Kind != ItemKind.Note)
        {
            var row = $"[data-item='{item.Id}']";
            await OpenTimeEditAsync(item, Today, Times.ContainsKey(item.Id) ? $"{row} .time-chip" : $"{row} .meta");
        }
    }

    // ---- flashing rows -----------------------------------------------------------------------------------------

    private Timer? _flashTimer;

    private void FlashItems(IEnumerable<Guid> ids)
    {
        _flash.Clear();
        _flash.UnionWith(ids);
        _flashTimer?.Dispose();
        // DEV NOTE: System.Threading.Timer calls back on a thread-pool thread; InvokeAsync hops back onto this
        // component's render queue before touching state (Go: send on a channel the UI goroutine owns).
        _flashTimer = new Timer(_ => InvokeAsync(() =>
        {
            _flash.Clear();
            StateHasChanged();
        }), null, TimeSpan.FromSeconds(1.8), Timeout.InfiniteTimeSpan);
    }
}
