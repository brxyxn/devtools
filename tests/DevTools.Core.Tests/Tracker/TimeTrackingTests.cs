using DevTools.Core.Tracker;
using DevTools.Tests.Shared;

namespace DevTools.Core.Tests.Tracker;

// v1.15.0 time tracking: the status drives the clock, entries split at local midnight, corrections and Undo,
// the switch, carry-over of Doing items, formats and estimates.
public class TimeTrackingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Wednesday 2 Dec 2026, 09:00 UTC (the clock's zone is UTC unless a test sets another).
    private static readonly DateTimeOffset _wednesday9 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly _wednesday = new(2026, 12, 2);

    private readonly InMemoryTrackerStore _store = new();
    private readonly MemorySettingsStore _settings = new();
    private readonly FakeClock _clock = new(_wednesday9);

    private TrackerService Service(bool on = true)
    {
        _settings.Values[TrackerSettingKeys.TimeTracking] = on;
        return new TrackerService(_store, _settings, _clock);
    }

    private async Task<ItemTime> TimeAsync(TrackerService tracker, Guid id, DateOnly? day = null) =>
        (await tracker.ItemTimesAsync([id], day ?? tracker.Today, Ct)).GetValueOrDefault(id) ?? ItemTime.None;

    private void Minutes(int minutes) => _clock.Advance(TimeSpan.FromMinutes(minutes));

    // ---- the clock follows the status -------------------------------------------------------------------------

    [Fact]
    public async Task Doing_starts_the_clock_blocked_and_todo_pause_it_done_stops_it_and_reopening_adds_to_the_total()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Fix flaky checkout E2E test"), Ct)).After.Id;
        Assert.Empty(_store.TimeEntries);

        await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);
        Assert.True(Assert.Single(_store.TimeEntries).IsRunning);
        Minutes(30);

        await tracker.SetStatusAsync(id, ItemStatus.Blocked, "waiting on infra", Ct);
        Minutes(60); // paused: does not count
        await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);
        Minutes(15);
        await tracker.SetStatusAsync(id, ItemStatus.Todo, ct: Ct);
        Minutes(60);
        await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);
        Minutes(10);
        await tracker.SetStatusAsync(id, ItemStatus.Done, ct: Ct);
        Minutes(60);

        var time = await TimeAsync(tracker, id);
        Assert.Equal(TimeSpan.FromMinutes(55), time.Total);
        Assert.False(time.Running);
        Assert.Equal(3, time.Sessions.Count);

        // Reopened: a new session adds to the same total.
        await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);
        Minutes(5);
        Assert.Equal(TimeSpan.FromMinutes(60), (await TimeAsync(tracker, id)).Total);
    }

    [Fact]
    public async Task Doing_to_doing_does_not_start_a_second_clock_and_creating_as_doing_starts_one()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Pair with Sam", Status: ItemStatus.Doing), Ct)).After.Id;
        await tracker.UpdateAsync(id, new ItemPatch(Status: ItemStatus.Doing, Title: "Pair with Sam on retries"), Ct);

        Assert.Single(_store.TimeEntries, e => e.IsRunning && e.ItemId == id);
    }

    [Fact]
    public async Task Notes_never_get_time()
    {
        var tracker = Service();
        var note = (await tracker.CreateAsync(new NewItem("Remember the retro", ItemKind.Note, Status: ItemStatus.Doing), Ct)).After;
        await tracker.SetStatusAsync(note.Id, ItemStatus.Doing, ct: Ct);

        Assert.Empty(_store.TimeEntries);

        // A Doing task turned into a note stops counting.
        var task = (await tracker.CreateAsync(new NewItem("Spike", Status: ItemStatus.Doing), Ct)).After;
        await tracker.UpdateAsync(task.Id, new ItemPatch(Kind: ItemKind.Note), Ct);
        Assert.DoesNotContain(_store.TimeEntries, e => e.IsRunning);
    }

    [Fact]
    public async Task Two_doing_items_both_count_in_full()
    {
        var tracker = Service();
        var a = (await tracker.CreateAsync(new NewItem("Review PR", Status: ItemStatus.Doing), Ct)).After.Id;
        var b = (await tracker.CreateAsync(new NewItem("Watch the deploy", Status: ItemStatus.Doing), Ct)).After.Id;

        Minutes(40);

        Assert.Equal(TimeSpan.FromMinutes(40), (await TimeAsync(tracker, a)).Day);
        Assert.Equal(TimeSpan.FromMinutes(40), (await TimeAsync(tracker, b)).Day);
        Assert.Equal(TimeSpan.FromMinutes(80), await tracker.TrackedOnAsync(_wednesday, Ct));
    }

    [Fact]
    public async Task With_the_switch_off_no_clock_starts()
    {
        var tracker = Service(on: false);
        var id = (await tracker.CreateAsync(new NewItem("Quiet work"), Ct)).After.Id;
        await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);

        Assert.Empty(_store.TimeEntries);
    }

    [Fact]
    public async Task Undo_redo_and_restore_follow_the_status()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Rotate staging DB credentials"), Ct)).After.Id;
        var change = await tracker.SetStatusAsync(id, ItemStatus.Doing, ct: Ct);
        Minutes(20);

        await tracker.RestoreAsync(id, change.Before, Ct); // Undo: back to To do
        Assert.DoesNotContain(_store.TimeEntries, e => e.IsRunning);
        Minutes(20);

        await tracker.RestoreAsync(id, change.After, Ct); // Redo: Doing again
        Assert.Contains(_store.TimeEntries, e => e.IsRunning);
        Minutes(10);

        Assert.Equal(TimeSpan.FromMinutes(30), (await TimeAsync(tracker, id)).Total);
    }

    [Fact]
    public async Task Deleting_hides_the_time_and_undo_brings_both_back()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Throwaway spike", Status: ItemStatus.Doing), Ct)).After.Id;
        Minutes(25);

        var delete = await tracker.DeleteAsync(id, Ct);
        Assert.DoesNotContain(_store.TimeEntries, e => e.IsRunning); // its clock stopped
        Assert.Equal(TimeSpan.Zero, await tracker.TrackedOnAsync(_wednesday, Ct));
        Assert.Equal(TimeSpan.Zero, (await TimeAsync(tracker, id)).Total);

        await tracker.RestoreAsync(id, delete.Before, Ct);
        Assert.Equal(TimeSpan.FromMinutes(25), (await TimeAsync(tracker, id)).Total);
        Assert.Contains(_store.TimeEntries, e => e.IsRunning && e.ItemId == id);
    }

    // ---- app closed, midnight ---------------------------------------------------------------------------------

    [Fact]
    public async Task Closed_overnight_the_night_counts_split_at_local_midnight_and_the_item_moves_to_today()
    {
        // Mexico City (UTC-6): 18:00 Wednesday local is 00:00 Thursday UTC.
        var mexico = TimeZoneInfo.CreateCustomTimeZone("UTC-6", TimeSpan.FromHours(-6), "UTC-6", "UTC-6");
        _clock.Zone = mexico;
        _clock.UtcNow = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Long migration", Status: ItemStatus.Doing), Ct)).After.Id;

        // "Closed" at 18:00, opened 09:00 the next morning: nothing ran in between, the stored start is enough.
        _clock.Advance(TimeSpan.FromHours(15));
        var thursday = new DateOnly(2026, 12, 3);
        Assert.Equal(thursday, tracker.Today);

        var moved = await tracker.CarryOverDoingAsync(Ct);
        var item = Assert.Single(moved).After;
        Assert.Equal(thursday, item.Day);
        Assert.Equal(_wednesday, item.OriginDay); // shows "carried 1d"

        var time = await TimeAsync(tracker, id, thursday);
        Assert.Equal(TimeSpan.FromHours(9), time.Day);
        Assert.Equal(TimeSpan.FromHours(15), time.Total);
        Assert.Equal(TimeSpan.FromHours(6), (await TimeAsync(tracker, id, _wednesday)).Day);
        Assert.Equal(2, time.Days);
        Assert.Single(_store.TimeEntries); // one session, split only when read
    }

    [Fact]
    public async Task Only_doing_items_from_earlier_days_move_even_with_the_switch_off()
    {
        var tracker = Service(on: false);
        var doing = (await tracker.CreateAsync(new NewItem("Doing", Status: ItemStatus.Doing), Ct)).After.Id;
        var todo = (await tracker.CreateAsync(new NewItem("To do"), Ct)).After.Id;
        var blocked = (await tracker.CreateAsync(new NewItem("Blocked", Status: ItemStatus.Blocked), Ct)).After.Id;
        var done = (await tracker.CreateAsync(new NewItem("Done", Status: ItemStatus.Done), Ct)).After.Id;
        Assert.Empty(await tracker.CarryOverDoingAsync(Ct)); // nothing is from an earlier day yet

        _clock.Advance(TimeSpan.FromDays(2));
        var moved = await tracker.CarryOverDoingAsync(Ct);

        Assert.Equal([doing], moved.Select(c => c.After.Id));
        Assert.Equal(tracker.Today, (await tracker.GetAsync(doing, Ct))!.Day);
        foreach (var id in new[] { todo, blocked, done })
        {
            Assert.Equal(_wednesday, (await tracker.GetAsync(id, Ct))!.Day);
        }

        Assert.Equal([todo, blocked], (await tracker.PendingAsync(Ct)).Select(i => i.Id));
    }

    [Fact]
    public void A_session_over_midnight_counts_on_each_day_for_its_part()
    {
        var entry = new TimeEntry { Kind = TimeEntryKind.Clock, StartUtc = new DateTime(2026, 12, 2, 23, 0, 0, DateTimeKind.Utc), EndUtc = new DateTime(2026, 12, 3, 1, 30, 0, DateTimeKind.Utc) };

        var days = TimeMath.ByDay([entry], DateTime.UtcNow, TimeZoneInfo.Utc);

        Assert.Equal(TimeSpan.FromHours(1), days[_wednesday]);
        Assert.Equal(TimeSpan.FromMinutes(90), days[_wednesday.AddDays(1)]);
    }

    // ---- corrections ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_correction_sets_the_day_and_the_running_clock_keeps_counting_from_it_and_undo_removes_it()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Fix flaky test", Status: ItemStatus.Doing), Ct)).After.Id;
        Minutes(20);

        var correction = await tracker.SetTimeAsync(id, _wednesday, 84, Ct);
        Assert.NotNull(correction);
        Assert.Equal(64, correction.Minutes);
        Assert.Equal(TimeSpan.FromMinutes(84), (await TimeAsync(tracker, id)).Day);
        Assert.Equal(2, _store.TimeEntries.Count); // the session is not rewritten

        Minutes(6);
        Assert.Equal(TimeSpan.FromMinutes(90), (await TimeAsync(tracker, id)).Day);

        await tracker.RemoveCorrectionAsync(correction, Ct);
        Assert.Equal(TimeSpan.FromMinutes(26), (await TimeAsync(tracker, id)).Day);
    }

    [Fact]
    public async Task Correcting_down_and_to_the_same_value()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Stand-up", Status: ItemStatus.Doing), Ct)).After.Id;
        Minutes(45);
        await tracker.SetStatusAsync(id, ItemStatus.Done, ct: Ct);

        Assert.Null(await tracker.SetTimeAsync(id, _wednesday, 45, Ct));
        var down = await tracker.SetTimeAsync(id, _wednesday, 15, Ct);
        Assert.Equal(-30, down!.Minutes);
        Assert.Equal(TimeSpan.FromMinutes(15), (await TimeAsync(tracker, id)).Day);

        // An earlier day (from the report).
        await tracker.SetTimeAsync(id, _wednesday.AddDays(-1), 60, Ct);
        Assert.Equal(TimeSpan.FromMinutes(75), (await TimeAsync(tracker, id)).Total);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => tracker.SetTimeAsync(id, _wednesday, 25 * 60, Ct));
    }

    // ---- the switch -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Switching_off_closes_running_clocks_and_keeps_the_history_switching_on_starts_doing_items_from_now()
    {
        var tracker = Service();
        var id = (await tracker.CreateAsync(new NewItem("Long task", Status: ItemStatus.Doing), Ct)).After.Id;
        Minutes(30);

        await tracker.SetTimeTrackingAsync(false, Ct);
        Assert.False(await tracker.TimeTrackingOnAsync(Ct));
        Assert.DoesNotContain(_store.TimeEntries, e => e.IsRunning);
        Minutes(60);

        await tracker.SetTimeTrackingAsync(true, Ct);
        Assert.Single(_store.TimeEntries, e => e.IsRunning && e.ItemId == id);
        Minutes(10);

        Assert.Equal(TimeSpan.FromMinutes(40), (await TimeAsync(tracker, id)).Total);
    }

    [Fact]
    public async Task Switching_on_twice_does_not_start_a_second_clock_and_raises_the_event()
    {
        var tracker = Service();
        await tracker.CreateAsync(new NewItem("Doing", Status: ItemStatus.Doing), Ct);
        var raised = new List<bool>();
        tracker.TimeTrackingChanged += raised.Add;

        await tracker.SetTimeTrackingAsync(true, Ct);

        Assert.Single(_store.TimeEntries, e => e.IsRunning);
        Assert.Equal([true], raised);
    }

    // ---- formats ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1h 24m", 84)]
    [InlineData("1h24m", 84)]
    [InlineData("1h", 60)]
    [InlineData("90m", 90)]
    [InlineData("90 min", 90)]
    [InlineData("1.5h", 90)]
    [InlineData("1,5h", 90)]
    [InlineData("1:30", 90)]
    [InlineData(" 45 ", 45)]
    [InlineData("0", 0)]
    [InlineData("4H", 240)]
    public void Parses_durations(string text, int minutes)
    {
        Assert.True(TimeFormat.TryParse(text, out var parsed));
        Assert.Equal(minutes, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-5m")]
    [InlineData("1:75")]
    [InlineData("h")]
    [InlineData("1h 2h")]
    public void Refuses_other_text(string text) => Assert.False(TimeFormat.TryParse(text, out _));

    [Theory]
    [InlineData(0, "0m")]
    [InlineData(30, "<1m")]
    [InlineData(59, "<1m")]
    [InlineData(60, "1m")]
    [InlineData(45 * 60, "45m")]
    [InlineData(84 * 60 + 59, "1h 24m")]
    [InlineData(120 * 60, "2h")]
    [InlineData(10 * 3600, "10h")]
    [InlineData(11 * 3600 + 59 * 60, "11h")]
    public void Formats_durations(int seconds, string text) => Assert.Equal(text, TimeFormat.Short(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(84, "1h 24m")]
    [InlineData(790, "13h 10m")]
    [InlineData(1120, "18h 40m")]
    [InlineData(600, "10h")]
    public void Report_totals_keep_the_minutes(int minutes, string text) => Assert.Equal(text, TimeFormat.Long(TimeSpan.FromMinutes(minutes)));

    // ---- estimates --------------------------------------------------------------------------------------------

    [Fact]
    public void Estimate_states()
    {
        Assert.Equal(EstimateState.None, TimeMath.Estimate(null, TimeSpan.FromHours(5), true));
        Assert.Equal(EstimateState.Within, TimeMath.Estimate(240, TimeSpan.FromMinutes(190), false));
        Assert.Equal(EstimateState.Over, TimeMath.Estimate(30, TimeSpan.FromMinutes(65), false));
        Assert.Equal(EstimateState.Over, TimeMath.Estimate(180, TimeSpan.FromMinutes(295), true));
        Assert.Equal(EstimateState.Beaten, TimeMath.Estimate(60, TimeSpan.FromMinutes(40), true));
        Assert.Equal(EstimateState.Beaten, TimeMath.Estimate(60, TimeSpan.FromSeconds(3659), true)); // 60m shown: on it
    }

    [Fact]
    public void Progress_and_done_toast_text()
    {
        Assert.Equal("3h 10m of 4h · 50m left", TimeMath.Progress(TimeSpan.FromMinutes(190), 240));
        Assert.Equal("4h 55m of 4h · 55m over", TimeMath.Progress(TimeSpan.FromMinutes(295), 240));

        var under = TimeMath.Done(TimeSpan.FromMinutes(40), 60)!;
        Assert.Equal("Done in 40m — 20m under your 1h estimate", under.Message);
        Assert.Equal("20m under", under.Highlight);
        Assert.True(under.Beaten);

        var over = TimeMath.Done(TimeSpan.FromMinutes(150), 120)!;
        Assert.Equal("Done in 2h 30m — 30m over your 2h estimate", over.Message);
        Assert.False(over.Beaten);

        Assert.Null(TimeMath.Done(TimeSpan.FromMinutes(40), null));
    }

    [Fact]
    public async Task Estimates_are_set_on_create_and_update_and_cleared_with_zero()
    {
        var tracker = Service();
        var item = (await tracker.CreateAsync(new NewItem("Review Ana's PR", EstimateMinutes: 30), Ct)).After;
        Assert.Equal(30, item.EstimateMinutes);

        var change = await tracker.UpdateAsync(item.Id, new ItemPatch(EstimateMinutes: 240), Ct);
        Assert.Equal(240, change.After.EstimateMinutes);
        Assert.Equal(30, change.Before!.EstimateMinutes); // Undo restores it from the snapshot

        Assert.Null((await tracker.UpdateAsync(item.Id, new ItemPatch(EstimateMinutes: 0), Ct)).After.EstimateMinutes);
        Assert.Null((await tracker.UpdateAsync(item.Id, new ItemPatch(Title: "Review the PR"), Ct)).After.EstimateMinutes);
    }

    // ---- the report -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_week_report_sums_per_day_sorts_by_total_and_counts_beaten_estimates_finished_that_week()
    {
        var tracker = Service();
        var monday = new DateOnly(2026, 11, 30);
        var fix = (await tracker.CreateAsync(new NewItem("Fix flaky checkout E2E test", EstimateMinutes: 240), Ct)).After.Id;
        var bump = (await tracker.CreateAsync(new NewItem("Bump Npgsql", EstimateMinutes: 60), Ct)).After.Id;
        var old = (await tracker.CreateAsync(new NewItem("Finished last week", EstimateMinutes: 10), Ct)).After.Id;
        _store.AddTime(
            Clock(fix, new DateTime(2026, 11, 30, 9, 0, 0), 30),
            Clock(fix, new DateTime(2026, 12, 1, 9, 0, 0), 76),
            Clock(bump, new DateTime(2026, 12, 2, 7, 0, 0), 40),
            Clock(old, new DateTime(2026, 11, 20, 7, 0, 0), 5));
        await tracker.SetStatusAsync(bump, ItemStatus.Done, ct: Ct);
        await tracker.SetStatusAsync(fix, ItemStatus.Doing, ct: Ct); // running since 09:00 Wed
        Minutes(84);

        var report = await tracker.WeekReportAsync(monday, Ct);

        Assert.Equal([fix, bump], report.Rows.Select(r => r.Item.Id));
        var fixRow = report.Rows[0];
        Assert.Equal([30, 76, 84, 0, 0, 0, 0], fixRow.Days.Select(d => (int)d.TotalMinutes));
        Assert.Equal(TimeSpan.FromMinutes(190), fixRow.Total);
        Assert.Equal(EstimateState.Within, fixRow.Estimate);
        Assert.Equal(EstimateState.Beaten, report.Rows[1].Estimate);
        Assert.Equal(TimeSpan.FromMinutes(124), report.DayTotals[2]);
        Assert.Equal(TimeSpan.FromMinutes(230), report.Total);
        Assert.Equal((1, 1), (report.EstimatesBeaten, report.EstimatesFinished));

        Assert.Empty((await tracker.WeekReportAsync(monday.AddDays(7), Ct)).Rows);
        Assert.Equal("30 Nov – 6 Dec", TimeReport.RangeLabel(monday));
        Assert.Equal("7–13 Dec", TimeReport.RangeLabel(monday.AddDays(7)));
        Assert.Equal(monday, TimeMath.WeekStart(new DateOnly(2026, 12, 6)));
    }

    private static TimeEntry Clock(Guid item, DateTime startUtc, int minutes) => new()
    {
        Id = Guid.NewGuid(),
        ItemId = item,
        Kind = TimeEntryKind.Clock,
        StartUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc),
        EndUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc).AddMinutes(minutes),
    };
}
