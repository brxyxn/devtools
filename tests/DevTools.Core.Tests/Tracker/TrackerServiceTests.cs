using DevTools.Core.Tracker;
using DevTools.Tests.Shared;

namespace DevTools.Core.Tests.Tracker;

public class TrackerServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Wednesday 2 Dec 2026, 09:00 UTC.
    private static readonly DateTimeOffset _wednesday9Utc = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryTrackerStore _store = new();
    private readonly MemorySettingsStore _settings = new();

    private TrackerService Service(FakeClock clock) => new(_store, _settings, clock);

    [Fact]
    public async Task A_ticket_key_in_the_title_links_the_item_and_uses_the_url_template()
    {
        _settings.Values[TrackerSettingKeys.TicketUrlTemplates] = new Dictionary<string, string> { ["PAY"] = "https://jira.example.com/browse/{key}" };
        var tracker = Service(new FakeClock(_wednesday9Utc));

        var item = (await tracker.CreateAsync(new NewItem("Review PAY-1423 refund flow"), Ct)).After;

        Assert.Equal(ItemKind.Ticket, item.Kind);
        Assert.Equal("PAY-1423", item.TicketKey);
        Assert.Equal("https://jira.example.com/browse/PAY-1423", item.TicketUrl);
    }

    [Fact]
    public async Task Lower_case_keys_stay_plain_tasks()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));

        var item = (await tracker.CreateAsync(new NewItem("check ops-88 later"), Ct)).After;

        Assert.Equal(ItemKind.Task, item.Kind);
        Assert.Null(item.TicketKey);
    }

    [Fact]
    public async Task Open_items_roll_over_at_local_midnight_and_keep_their_age()
    {
        // 23:30 in Mexico City (UTC-6) on Wednesday is already Thursday in UTC: the local day decides.
        var mexico = TimeZoneInfo.CreateCustomTimeZone("UTC-6", TimeSpan.FromHours(-6), "UTC-6", "UTC-6");
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 3, 5, 30, 0, TimeSpan.Zero), mexico);
        var tracker = Service(clock);
        Assert.Equal(new DateOnly(2026, 12, 2), tracker.Today);

        var open = (await tracker.CreateAsync(new NewItem("Fix OPS-88 alert noise"), Ct)).After;
        var done = (await tracker.CreateAsync(new NewItem("Ship it", Status: ItemStatus.Done), Ct)).After;
        Assert.Empty(await tracker.PendingAsync(Ct));

        clock.Advance(TimeSpan.FromHours(1)); // 00:30 Thursday local
        Assert.Equal(new DateOnly(2026, 12, 3), tracker.Today);

        var pending = await tracker.PendingAsync(Ct);
        Assert.Equal([open.Id], pending.Select(i => i.Id));
        Assert.DoesNotContain(pending, i => i.Id == done.Id);

        // Moving it to today keeps where it came from, so the age ("1 day") survives.
        var moved = (await tracker.MoveAsync(open.Id, tracker.Today, Ct)).After;
        Assert.Equal(new DateOnly(2026, 12, 2), moved.OriginDay);
        Assert.Equal(1, TrackerDays.Age(moved.OriginDay, tracker.Today));
        Assert.Empty(await tracker.PendingAsync(Ct));
    }

    [Fact]
    public async Task Rescheduling_resets_the_age()
    {
        var clock = new FakeClock(_wednesday9Utc);
        var tracker = Service(clock);
        var item = (await tracker.CreateAsync(new NewItem("Write notes"), Ct)).After;

        var later = (await tracker.RescheduleAsync(item.Id, new DateOnly(2026, 12, 4), Ct)).After;

        Assert.Equal(new DateOnly(2026, 12, 4), later.Day);
        Assert.Equal(new DateOnly(2026, 12, 4), later.OriginDay);
    }

    [Fact]
    public async Task New_items_go_last_and_reordering_is_saved()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));
        var a = (await tracker.CreateAsync(new NewItem("A"), Ct)).After;
        var b = (await tracker.CreateAsync(new NewItem("B"), Ct)).After;
        var c = (await tracker.CreateAsync(new NewItem("C"), Ct)).After;
        Assert.Equal(["A", "B", "C"], (await tracker.DayAsync(tracker.Today, Ct)).Select(i => i.Title));

        await tracker.ReorderAsync([c.Id, a.Id, b.Id], Ct);

        Assert.Equal(["C", "A", "B"], (await tracker.DayAsync(tracker.Today, Ct)).Select(i => i.Title));
    }

    [Fact]
    public async Task Delete_is_soft_and_the_before_snapshot_restores_it()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));
        var item = (await tracker.CreateAsync(new NewItem("Keep me", Priority: 1), Ct)).After;

        var change = await tracker.DeleteAsync(item.Id, Ct);

        Assert.Empty(await tracker.DayAsync(tracker.Today, Ct));
        Assert.NotNull((await _store.GetAsync(item.Id, Ct))!.DeletedUtc); // still stored

        await tracker.RestoreAsync(item.Id, change.Before, Ct);

        var back = Assert.Single(await tracker.DayAsync(tracker.Today, Ct));
        Assert.Equal("Keep me", back.Title);
        Assert.Equal(1, back.Priority);
    }

    [Fact]
    public async Task Restoring_a_null_snapshot_undoes_a_create()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));
        var change = await tracker.CreateAsync(new NewItem("Created by mistake"), Ct);

        await tracker.RestoreAsync(change.After.Id, change.Before, Ct);

        Assert.Empty(await tracker.DayAsync(tracker.Today, Ct));
    }

    [Fact]
    public async Task Status_done_stamps_the_time_and_blocked_keeps_its_note()
    {
        var clock = new FakeClock(_wednesday9Utc);
        var tracker = Service(clock);
        var item = (await tracker.CreateAsync(new NewItem("Rotate creds"), Ct)).After;

        var blocked = (await tracker.SetStatusAsync(item.Id, ItemStatus.Blocked, "waiting on infra", Ct)).After;
        Assert.Equal("waiting on infra", blocked.BlockedNote);

        var done = (await tracker.SetStatusAsync(item.Id, ItemStatus.Done, ct: Ct)).After;
        Assert.Equal(_wednesday9Utc.UtcDateTime, done.DoneUtc);
    }

    [Fact]
    public async Task Changes_raise_the_changed_event_with_the_item_id()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));
        var seen = new List<Guid>();
        tracker.Changed += ids => seen.AddRange(ids);

        var item = (await tracker.CreateAsync(new NewItem("Watch me"), Ct)).After;
        await tracker.SetStatusAsync(item.Id, ItemStatus.Doing, ct: Ct);

        Assert.Equal([item.Id, item.Id], seen);
    }

    [Fact]
    public async Task Unknown_ids_throw()
    {
        var tracker = Service(new FakeClock(_wednesday9Utc));

        await Assert.ThrowsAsync<UnknownItemException>(() => tracker.SetStatusAsync(Guid.NewGuid(), ItemStatus.Done, ct: Ct));
    }
}
