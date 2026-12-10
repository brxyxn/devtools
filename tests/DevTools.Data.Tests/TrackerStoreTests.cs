using DevTools.Core.Tracker;

namespace DevTools.Data.Tests;

/// <summary>The tracker tables on a migrated SQLite database: items, soft delete, captures with their actions.</summary>
public sealed class TrackerStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly _today = new(2026, 12, 2);

    private readonly TestDatabase _db = new();
    private readonly SqliteTrackerStore _store;

    public TrackerStoreTests() => _store = new SqliteTrackerStore(_db);

    public void Dispose() => _db.Dispose();

    private static Item NewItem(string title, DateOnly day, int sort = 0, ItemStatus status = ItemStatus.Todo) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Day = day,
        OriginDay = day,
        SortOrder = sort,
        Status = status,
        Tags = ["infra", "q4"],
        CreatedUtc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
        UpdatedUtc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
    };

    [Fact]
    public async Task Items_round_trip_with_tags_and_enums_and_update_in_place()
    {
        var item = NewItem("Rotate creds", _today);
        item.Kind = ItemKind.Ticket;
        item.TicketKey = "OPS-88";
        await _store.SaveAsync(item, Ct);

        item.Status = ItemStatus.Blocked;
        item.BlockedNote = "waiting on infra";
        await _store.SaveAsync(item, Ct);

        var back = (await _store.GetAsync(item.Id, Ct))!;
        Assert.Equal(ItemKind.Ticket, back.Kind);
        Assert.Equal(ItemStatus.Blocked, back.Status);
        Assert.Equal("waiting on infra", back.BlockedNote);
        Assert.Equal(["infra", "q4"], back.Tags);
        Assert.Equal(_today, back.OriginDay);
    }

    [Fact]
    public async Task Queries_filter_by_day_range_and_open_and_hide_soft_deleted_items()
    {
        var yesterdayOpen = NewItem("Yesterday open", _today.AddDays(-1));
        var yesterdayDone = NewItem("Yesterday done", _today.AddDays(-1), 1, ItemStatus.Done);
        var second = NewItem("Second", _today, sort: 1);
        var first = NewItem("First", _today, sort: 0);
        var deleted = NewItem("Deleted", _today, sort: 2);
        deleted.DeletedUtc = DateTime.UtcNow;
        await _store.SaveAllAsync([yesterdayOpen, yesterdayDone, second, first, deleted], Ct);

        Assert.Equal(["First", "Second"], (await _store.QueryAsync(new ItemQuery(Day: _today), Ct)).Select(i => i.Title));
        Assert.Equal(["Yesterday open"], (await _store.QueryAsync(new ItemQuery(To: _today.AddDays(-1), OpenOnly: true), Ct)).Select(i => i.Title));
        Assert.Equal(4, (await _store.QueryAsync(ItemQuery.All, Ct)).Count);
        Assert.Single(await _store.QueryAsync(ItemQuery.All with { Limit = 1 }, Ct));
        Assert.NotNull(await _store.GetAsync(deleted.Id, Ct)); // Undo can still find it
    }

    [Fact]
    public async Task Captures_save_and_replace_their_actions()
    {
        var capture = new CaptureMessage
        {
            Id = Guid.NewGuid(),
            Day = _today,
            Source = CaptureSource.Voice,
            Text = "started PAY-1423",
            Provider = "Claude",
            Model = "claude-test",
            CreatedUtc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
            State = CaptureState.Running,
        };
        capture.Actions.Add(new AppliedAction { CaptureId = capture.Id, Index = 0, FunctionName = "create_item", State = ActionState.Applied, AfterJson = "{}" });
        await _store.SaveCaptureAsync(capture, Ct);

        capture.State = CaptureState.Completed;
        capture.ResponseText = "Done.";
        capture.Actions.Add(new AppliedAction { CaptureId = capture.Id, Index = 1, FunctionName = "delete_item", State = ActionState.NeedsConfirmation });
        await _store.SaveCaptureAsync(capture, Ct);

        var back = (await _store.GetCaptureAsync(capture.Id, Ct))!;
        Assert.Equal(CaptureState.Completed, back.State);
        Assert.Equal(CaptureSource.Voice, back.Source);
        Assert.Equal(["create_item", "delete_item"], back.Actions.OrderBy(a => a.Index).Select(a => a.FunctionName));
        Assert.Single(await _store.CapturesAsync(_today, Ct));
        Assert.Empty(await _store.CapturesAsync(_today.AddDays(1), Ct));
    }

    // ---- v1.15.0 time entries ------------------------------------------------------------------------------------

    private static TimeEntry Clock(Guid item, int startHour, int? endHour) => new()
    {
        Id = Guid.NewGuid(),
        ItemId = item,
        Kind = TimeEntryKind.Clock,
        StartUtc = new DateTime(2026, 12, 2, startHour, 0, 0, DateTimeKind.Utc),
        EndUtc = endHour is { } h ? new DateTime(2026, 12, 2, h, 0, 0, DateTimeKind.Utc) : null,
    };

    [Fact]
    public async Task Time_entries_save_with_the_item_and_are_queried_by_item_running_and_range()
    {
        var item = NewItem("Fix flaky test", _today, status: ItemStatus.Doing);
        item.EstimateMinutes = 240;
        var closed = Clock(item.Id, 8, 9);
        var running = Clock(item.Id, 10, null);
        var correction = new TimeEntry
        {
            Id = Guid.NewGuid(),
            ItemId = item.Id,
            Kind = TimeEntryKind.Correction,
            Day = _today,
            Minutes = -15,
            StartUtc = new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc),
            EndUtc = new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc),
        };
        await _store.SaveWithTimeAsync([item], new TimeEntryChanges([closed, running, correction], []), Ct);

        Assert.Equal(240, (await _store.GetAsync(item.Id, Ct))!.EstimateMinutes);
        Assert.Equal([closed.Id, running.Id, correction.Id], (await _store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [item.Id]), Ct)).Select(e => e.Id));
        var open = Assert.Single(await _store.TimeEntriesAsync(TimeEntryQuery.Running, Ct));
        Assert.Equal(running.Id, open.Id);
        Assert.Equal(DateTimeKind.Utc, open.StartUtc.Kind);

        // A range: clocks overlapping it and corrections on its days.
        var range = new TimeEntryQuery(
            FromUtc: new DateTime(2026, 12, 2, 9, 30, 0, DateTimeKind.Utc), ToUtc: new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            FromDay: _today, ToDay: _today);
        Assert.Equal([running.Id, correction.Id], (await _store.TimeEntriesAsync(range, Ct)).Select(e => e.Id));

        // Stopping the clock is an update; removing the correction a delete; both in one save.
        running.EndUtc = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        item.Status = ItemStatus.Done;
        await _store.SaveWithTimeAsync([item], new TimeEntryChanges([running], [correction.Id]), Ct);
        Assert.Empty(await _store.TimeEntriesAsync(TimeEntryQuery.Running, Ct));
        Assert.Equal(2, (await _store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [item.Id]), Ct)).Count);
        Assert.Equal(ItemStatus.Done, (await _store.GetAsync(item.Id, Ct))!.Status);
    }

    [Fact]
    public async Task Time_of_a_soft_deleted_item_is_hidden_with_it()
    {
        var item = NewItem("Spike", _today);
        await _store.SaveWithTimeAsync([item], new TimeEntryChanges([Clock(item.Id, 8, 9)], []), Ct);

        item.DeletedUtc = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        await _store.SaveAsync(item, Ct);
        Assert.Empty(await _store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [item.Id]), Ct));

        item.DeletedUtc = null;
        await _store.SaveAsync(item, Ct);
        Assert.Single(await _store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [item.Id]), Ct));
    }
}
