using System.Text.Json;
using DevTools.Core.Settings;

namespace DevTools.Core.Tracker;

/// <summary>A new item. Unset fields get defaults: kind Task, status To do, today.</summary>
public sealed record NewItem(
    string Title,
    ItemKind Kind = ItemKind.Task,
    string? Details = null,
    ItemStatus Status = ItemStatus.Todo,
    int? Priority = null,
    DateOnly? Day = null,
    DateTime? DueUtc = null,
    string? TicketKey = null,
    string? TicketUrl = null,
    IReadOnlyList<string>? Tags = null,
    string? BlockedNote = null,
    int? EstimateMinutes = null);

/// <summary>Fields to change; null means "leave as is". An empty string clears a text field, priority 0 and estimate 0 clear them.</summary>
public sealed record ItemPatch(
    string? Title = null,
    ItemKind? Kind = null,
    string? Details = null,
    ItemStatus? Status = null,
    string? BlockedNote = null,
    int? Priority = null,
    DateTime? DueUtc = null,
    bool ClearDue = false,
    string? TicketKey = null,
    string? TicketUrl = null,
    IReadOnlyList<string>? Tags = null,
    int? EstimateMinutes = null);

/// <summary>An item before and after a change. <see cref="Before"/> is null when the change created it.</summary>
public sealed record ItemChange(Item? Before, Item After);

/// <summary>
/// Every change to tracker items goes through here: the page, the REST API and the AI functions. Each change
/// returns the item before and after, which is what Undo and the action cards need. <see cref="Changed"/> tells
/// every open tab to reload.
/// </summary>
// DEV NOTE: a singleton shared by all browser tabs and the REST endpoints. It keeps no state of its own besides
// the event, so concurrent calls are fine: each one reads and writes through the store.
public sealed class TrackerService(ITrackerStore store, ISettingsStore settings, TimeProvider clock)
{
    public const int MaxTitleLength = 300;

    /// <summary>Raised after any item changes, with the ids that changed. Time changes raise it too (v1.15.0).</summary>
    public event Action<IReadOnlyCollection<Guid>>? Changed;

    /// <summary>v1.15.0: raised when Settings → Time tracking is switched, with the new value.</summary>
    public event Action<bool>? TimeTrackingChanged;

    // v1.15.0: one change at a time. Starting a clock reads "is one running?" and then writes; two changes of the same
    // item at once could otherwise both start one.
    // DEV NOTE: SemaphoreSlim(1, 1) is the async-friendly mutex (Go: sync.Mutex; there is no `lock` across `await`).
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TimeProvider Clock => clock;

    public DateOnly Today => TrackerDays.Today(clock);

    public Task<Item?> GetAsync(Guid id, CancellationToken ct = default) => store.GetAsync(id, ct);

    /// <summary>Items on <paramref name="day"/>, in their saved order.</summary>
    public Task<IReadOnlyList<Item>> DayAsync(DateOnly day, CancellationToken ct = default) =>
        store.QueryAsync(new ItemQuery(Day: day), ct);

    /// <summary>Open items from days before today: what rolled over.</summary>
    public Task<IReadOnlyList<Item>> PendingAsync(CancellationToken ct = default) =>
        store.QueryAsync(new ItemQuery(To: Today.AddDays(-1), OpenOnly: true), ct);

    /// <summary>Open items on today and earlier days, at most <paramref name="limit"/>: what the AI sees.</summary>
    public Task<IReadOnlyList<Item>> OpenItemsAsync(int limit = 200, CancellationToken ct = default) =>
        store.QueryAsync(new ItemQuery(To: Today, OpenOnly: true, Limit: limit), ct);

    public Task<IReadOnlyList<Item>> QueryAsync(ItemQuery query, CancellationToken ct = default) => store.QueryAsync(query, ct);

    public async Task<ItemChange> CreateAsync(NewItem input, CancellationToken ct = default)
    {
        var title = CleanTitle(input.Title);
        var now = Now;
        var day = input.Day ?? Today;

        // A ticket key in the title or details links the item when no key was given.
        var key = NullIfBlank(input.TicketKey) ?? TicketKeys.Find(title).FirstOrDefault() ?? TicketKeys.Find(input.Details).FirstOrDefault();
        var kind = input.Kind == ItemKind.Task && key is not null ? ItemKind.Ticket : input.Kind;

        var item = new Item
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Title = title,
            Details = NullIfBlank(input.Details),
            Status = input.Status,
            BlockedNote = input.Status == ItemStatus.Blocked ? NullIfBlank(input.BlockedNote) : null,
            Priority = ValidPriority(input.Priority),
            Day = day,
            OriginDay = day,
            DueUtc = input.DueUtc,
            TicketKey = key,
            TicketUrl = NullIfBlank(input.TicketUrl) ?? (key is null ? null : await TicketUrlAsync(key, ct)),
            Tags = CleanTags(input.Tags),
            SortOrder = await NextSortOrderAsync(day, ct),
            CreatedUtc = now,
            UpdatedUtc = now,
            DoneUtc = input.Status == ItemStatus.Done ? now : null,
            EstimateMinutes = ValidEstimate(input.EstimateMinutes),
        };

        await LockedAsync(() => SaveWithClockAsync(item, ct), ct);
        Raise(item.Id);
        return new ItemChange(null, item.Clone());
    }

    public Task<ItemChange> UpdateAsync(Guid id, ItemPatch patch, CancellationToken ct = default) =>
        ChangeAsync(id, async item =>
        {
            if (patch.Title is not null)
            {
                item.Title = CleanTitle(patch.Title);
            }

            if (patch.Kind is { } kind)
            {
                item.Kind = kind;
            }

            if (patch.Details is not null)
            {
                item.Details = NullIfBlank(patch.Details);
            }

            if (patch.Priority is { } priority)
            {
                item.Priority = ValidPriority(priority);
            }

            if (patch.ClearDue)
            {
                item.DueUtc = null;
            }
            else if (patch.DueUtc is { } due)
            {
                item.DueUtc = due;
            }

            if (patch.Tags is not null)
            {
                item.Tags = CleanTags(patch.Tags);
            }

            if (patch.EstimateMinutes is { } estimate)
            {
                item.EstimateMinutes = ValidEstimate(estimate);
            }

            if (patch.TicketKey is not null)
            {
                item.TicketKey = NullIfBlank(patch.TicketKey);
                item.TicketUrl = NullIfBlank(patch.TicketUrl) ?? (item.TicketKey is null ? null : await TicketUrlAsync(item.TicketKey, ct));
            }
            else if (patch.TicketUrl is not null)
            {
                item.TicketUrl = NullIfBlank(patch.TicketUrl);
            }

            if (patch.Status is { } status)
            {
                ApplyStatus(item, status, patch.BlockedNote);
            }
            else if (patch.BlockedNote is not null && item.Status == ItemStatus.Blocked)
            {
                item.BlockedNote = NullIfBlank(patch.BlockedNote);
            }
        }, ct);

    public Task<ItemChange> SetStatusAsync(Guid id, ItemStatus status, string? note = null, CancellationToken ct = default) =>
        ChangeAsync(id, item =>
        {
            ApplyStatus(item, status, note);
            return Task.CompletedTask;
        }, ct);

    /// <summary>A new plan for the item: moves it to <paramref name="day"/> and restarts its age there.</summary>
    public Task<ItemChange> RescheduleAsync(Guid id, DateOnly day, CancellationToken ct = default) =>
        ChangeAsync(id, async item =>
        {
            item.Day = day;
            item.OriginDay = day;
            item.SortOrder = await NextSortOrderAsync(day, ct);
        }, ct);

    /// <summary>Carries the item to <paramref name="day"/> (Move to today, Carry to tomorrow), keeping its age.</summary>
    public Task<ItemChange> MoveAsync(Guid id, DateOnly day, CancellationToken ct = default) =>
        ChangeAsync(id, async item =>
        {
            item.Day = day;
            item.SortOrder = await NextSortOrderAsync(day, ct);
        }, ct);

    public Task<ItemChange> LinkTicketAsync(Guid id, string key, string? url = null, CancellationToken ct = default) =>
        ChangeAsync(id, async item =>
        {
            item.TicketKey = key.Trim();
            item.TicketUrl = NullIfBlank(url) ?? await TicketUrlAsync(item.TicketKey, ct);
            if (item.Kind == ItemKind.Task)
            {
                item.Kind = ItemKind.Ticket;
            }
        }, ct);

    /// <summary>Soft delete. The item disappears from every view; <see cref="RestoreAsync"/> with the before snapshot brings it back.</summary>
    public Task<ItemChange> DeleteAsync(Guid id, CancellationToken ct = default) =>
        ChangeAsync(id, item =>
        {
            item.DeletedUtc = Now;
            return Task.CompletedTask;
        }, ct);

    /// <summary>
    /// Writes a snapshot back (Undo / Redo). A null snapshot means "the item did not exist": the item is soft-deleted.
    /// </summary>
    /// <remarks>v1.15.0: the clock follows the restored status, so Undo / Redo / Roll back start and stop it too.</remarks>
    public async Task RestoreAsync(Guid id, Item? snapshot, CancellationToken ct = default)
    {
        var changed = await LockedAsync(async () =>
        {
            if (snapshot is null)
            {
                var current = await store.GetAsync(id, ct);
                if (current is null || current.DeletedUtc is not null)
                {
                    return false;
                }

                current.DeletedUtc = Now;
                current.UpdatedUtc = Now;
                await SaveWithClockAsync(current, ct);
            }
            else
            {
                var restored = snapshot.Clone();
                restored.UpdatedUtc = Now;
                await SaveWithClockAsync(restored, ct);
            }

            return true;
        }, ct);

        if (changed)
        {
            Raise(id);
        }
    }

    /// <summary>Saves a new order: the ids get sort positions 0, 1, 2… in the order given.</summary>
    public async Task ReorderAsync(IReadOnlyList<Guid> orderedIds, CancellationToken ct = default)
    {
        var items = new List<Item>();
        for (var i = 0; i < orderedIds.Count; i++)
        {
            if (await store.GetAsync(orderedIds[i], ct) is { } item && item.SortOrder != i)
            {
                item.SortOrder = i;
                items.Add(item);
            }
        }

        if (items.Count > 0)
        {
            await store.SaveAllAsync(items, ct);
            Raise([.. items.Select(i => i.Id)]);
        }
    }

    /// <summary>Moves every listed item to today, keeping their age ("Move all to today").</summary>
    public async Task<IReadOnlyList<ItemChange>> MoveAllAsync(IEnumerable<Guid> ids, DateOnly day, CancellationToken ct = default)
    {
        var changes = new List<ItemChange>();
        foreach (var id in ids)
        {
            changes.Add(await MoveAsync(id, day, ct));
        }

        return changes;
    }

    /// <summary>Per-prefix ticket URL templates from Settings ("PAY" → "https://jira.example.com/browse/{key}").</summary>
    public Task<Dictionary<string, string>> TicketTemplatesAsync(CancellationToken ct = default) =>
        settings.GetAsync(TrackerSettingKeys.TicketUrlTemplates, new Dictionary<string, string>(), ct);

    // ---- time tracking (v1.15.0) -------------------------------------------------------------------------------

    /// <summary>Settings → Time tracking. Off by default.</summary>
    public Task<bool> TimeTrackingOnAsync(CancellationToken ct = default) =>
        settings.GetAsync(TrackerSettingKeys.TimeTracking, false, ct);

    /// <summary>
    /// Switches time tracking. Off closes every running clock now (recorded time is kept); on starts a clock, from
    /// now, for every item that is Doing.
    /// </summary>
    public async Task SetTimeTrackingAsync(bool on, CancellationToken ct = default)
    {
        var ids = await LockedAsync(async () =>
        {
            await settings.SetAsync(TrackerSettingKeys.TimeTracking, on, ct);
            var running = await store.TimeEntriesAsync(TimeEntryQuery.Running, ct);
            var now = Now;
            List<TimeEntry> save;
            if (on)
            {
                var doing = (await store.QueryAsync(ItemQuery.All with { OpenOnly = true }, ct)).Where(TimeMath.ShouldRun);
                save = [.. doing.Where(i => running.All(e => e.ItemId != i.Id)).Select(i => NewClock(i.Id, now))];
            }
            else
            {
                save = [.. running.Select(e => Stopped(e, now))];
            }

            if (save.Count > 0)
            {
                await store.SaveWithTimeAsync([], new TimeEntryChanges(save, []), ct);
            }

            return save.Select(e => e.ItemId).Distinct().ToList();
        }, ct);

        TimeTrackingChanged?.Invoke(on);
        if (ids.Count > 0)
        {
            Raise(ids);
        }
    }

    /// <summary>
    /// Moves every item still Doing on an earlier day to today, keeping its age ("carried Nd"). Runs at startup and at
    /// local midnight, whether time tracking is on or not. Its clock keeps running across midnight.
    /// </summary>
    public async Task<IReadOnlyList<ItemChange>> CarryOverDoingAsync(CancellationToken ct = default)
    {
        var today = Today;
        var stale = (await store.QueryAsync(new ItemQuery(To: today.AddDays(-1), OpenOnly: true), ct))
            .Where(i => i.Status == ItemStatus.Doing).ToList();
        var changes = new List<ItemChange>();
        foreach (var item in stale)
        {
            changes.Add(await MoveAsync(item.Id, today, ct));
        }

        return changes;
    }

    public Task<IReadOnlyList<TimeEntry>> TimeEntriesAsync(TimeEntryQuery query, CancellationToken ct = default) =>
        store.TimeEntriesAsync(query, ct);

    /// <summary>Each item's time for <paramref name="day"/> (items without entries are left out).</summary>
    public async Task<IReadOnlyDictionary<Guid, ItemTime>> ItemTimesAsync(IReadOnlyCollection<Guid> ids, DateOnly day, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, ItemTime>();
        }

        var entries = await store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: ids), ct);
        var now = Now;
        return entries.GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => TimeMath.Summarize(g, day, now, clock.LocalTimeZone));
    }

    /// <summary>Everything tracked on <paramref name="day"/>, all items together ("· 4h 12m tracked").</summary>
    public async Task<TimeSpan> TrackedOnAsync(DateOnly day, CancellationToken ct = default) =>
        (await WeekEntriesAsync(day, day, ct)).Values.Aggregate(TimeSpan.Zero, (sum, list) => sum + TimeMath.On(list, day, Now, clock.LocalTimeZone));

    /// <summary>The Time tab's week starting on <paramref name="weekStart"/> (a Monday).</summary>
    public async Task<TimeReport> WeekReportAsync(DateOnly weekStart, CancellationToken ct = default)
    {
        var inWeek = await WeekEntriesAsync(weekStart, weekStart.AddDays(6), ct);
        if (inWeek.Count == 0)
        {
            return TimeReport.Empty(weekStart);
        }

        // All of their entries (not just this week's), so estimates compare with the whole-task total.
        var all = await store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [.. inWeek.Keys]), ct);
        var items = new List<Item>();
        foreach (var id in inWeek.Keys)
        {
            if (await store.GetAsync(id, ct) is { DeletedUtc: null } item)
            {
                items.Add(item);
            }
        }

        return TimeReport.Build(weekStart, items, all, Now, clock.LocalTimeZone);
    }

    /// <summary>
    /// Sets the item's time on <paramref name="day"/> to <paramref name="minutes"/> by recording a correction for the
    /// difference; sessions are never rewritten, and a running clock keeps running from the new value. Returns the
    /// correction (for Undo), or null when nothing changed.
    /// </summary>
    public async Task<TimeEntry?> SetTimeAsync(Guid itemId, DateOnly day, int minutes, CancellationToken ct = default)
    {
        if (minutes is < 0 or > TimeMath.MaxDayMinutes)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), TimeFormat.ParseHint);
        }

        var correction = await LockedAsync(async () =>
        {
            var entries = await store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [itemId]), ct);
            var now = Now;
            var current = TimeMath.WholeMinutes(TimeMath.On(entries, day, now, clock.LocalTimeZone));
            if (current == minutes)
            {
                return null;
            }

            var entry = new TimeEntry
            {
                Id = Guid.NewGuid(),
                ItemId = itemId,
                Kind = TimeEntryKind.Correction,
                StartUtc = now,
                EndUtc = now,
                Day = day,
                Minutes = minutes - current,
            };
            await store.SaveWithTimeAsync([], new TimeEntryChanges([entry], []), ct);
            return entry;
        }, ct);

        if (correction is not null)
        {
            Raise(itemId);
        }

        return correction;
    }

    /// <summary>Undo of <see cref="SetTimeAsync"/>: removes the correction.</summary>
    public async Task RemoveCorrectionAsync(TimeEntry correction, CancellationToken ct = default)
    {
        if (correction.Kind != TimeEntryKind.Correction)
        {
            throw new ArgumentException("Only corrections can be removed.", nameof(correction));
        }

        await LockedAsync(() => store.SaveWithTimeAsync([], new TimeEntryChanges([], [correction.Id]), ct), ct);
        Raise(correction.ItemId);
    }

    // Entries that count on [from, to], grouped by item.
    private async Task<Dictionary<Guid, List<TimeEntry>>> WeekEntriesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var zone = clock.LocalTimeZone;
        var entries = await store.TimeEntriesAsync(new TimeEntryQuery(
            FromUtc: TimeMath.DayBoundsUtc(from, zone).Start,
            ToUtc: TimeMath.DayBoundsUtc(to, zone).End,
            FromDay: from,
            ToDay: to), ct);
        return entries.GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => g.ToList());
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<ItemChange> ChangeAsync(Guid id, Func<Item, Task> change, CancellationToken ct)
    {
        var result = await LockedAsync(async () =>
        {
            var item = await store.GetAsync(id, ct);
            if (item is null || item.DeletedUtc is not null)
            {
                throw new UnknownItemException(id);
            }

            var before = item.Clone();
            await change(item);
            item.UpdatedUtc = Now;
            await SaveWithClockAsync(item, ct);
            return new ItemChange(before, item.Clone());
        }, ct);
        Raise(id);
        return result;
    }

    // Saves the item; with time tracking on, also starts or stops its clock in the same transaction. The rule is
    // "a clock runs exactly while the item is a Doing task or ticket", checked against the stored entries rather than
    // the previous status, so it also repairs a missing or stray clock.
    private async Task SaveWithClockAsync(Item item, CancellationToken ct)
    {
        var time = await ClockChangesAsync([item], ct);
        if (time.IsEmpty)
        {
            await store.SaveAsync(item, ct);
        }
        else
        {
            await store.SaveWithTimeAsync([item], time, ct);
        }
    }

    private async Task<TimeEntryChanges> ClockChangesAsync(IReadOnlyCollection<Item> items, CancellationToken ct)
    {
        if (!await TimeTrackingOnAsync(ct))
        {
            return TimeEntryChanges.None;
        }

        var running = await store.TimeEntriesAsync(new TimeEntryQuery(ItemIds: [.. items.Select(i => i.Id)], RunningOnly: true), ct);
        var save = new List<TimeEntry>();
        var now = Now;
        foreach (var item in items)
        {
            var open = running.Where(e => e.ItemId == item.Id).ToList();
            if (TimeMath.ShouldRun(item) && open.Count == 0)
            {
                save.Add(NewClock(item.Id, now));
            }
            else if (!TimeMath.ShouldRun(item))
            {
                save.AddRange(open.Select(e => Stopped(e, now)));
            }
        }

        return new TimeEntryChanges(save, []);
    }

    private static TimeEntry NewClock(Guid itemId, DateTime now) =>
        new() { Id = Guid.NewGuid(), ItemId = itemId, Kind = TimeEntryKind.Clock, StartUtc = now };

    private static TimeEntry Stopped(TimeEntry entry, DateTime now)
    {
        var copy = entry.Clone();
        copy.EndUtc = now < copy.StartUtc ? copy.StartUtc : now;
        return copy;
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await work();
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task LockedAsync(Func<Task> work, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            await work();
            return true;
        }, ct);

    private void ApplyStatus(Item item, ItemStatus status, string? note)
    {
        item.Status = status;
        item.DoneUtc = status == ItemStatus.Done ? item.DoneUtc ?? Now : null;
        item.BlockedNote = status == ItemStatus.Blocked ? NullIfBlank(note) ?? item.BlockedNote : null;
    }

    private async Task<int> NextSortOrderAsync(DateOnly day, CancellationToken ct)
    {
        var items = await store.QueryAsync(new ItemQuery(Day: day), ct);
        return items.Count == 0 ? 0 : items.Max(i => i.SortOrder) + 1;
    }

    private async Task<string?> TicketUrlAsync(string key, CancellationToken ct) =>
        TicketKeys.UrlFor(key, await TicketTemplatesAsync(ct));

    private void Raise(params IReadOnlyCollection<Guid> ids) => Changed?.Invoke(ids);

    private static string CleanTitle(string title)
    {
        var clean = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length == 0)
        {
            throw new ArgumentException("An item needs a title.", nameof(title));
        }

        return clean.Length > MaxTitleLength ? clean[..MaxTitleLength] : clean;
    }

    private static List<string> CleanTags(IEnumerable<string>? tags) =>
        tags?.Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];

    private static int? ValidPriority(int? priority) => priority is >= 1 and <= 3 ? priority : null;

    private static int? ValidEstimate(int? minutes) => minutes is > 0 and <= TimeMath.MaxEstimateMinutes ? minutes : null;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>An id that names no item (or a deleted one). The AI functions report it instead of failing the capture.</summary>
public sealed class UnknownItemException(Guid id) : Exception($"No item with id {id}.")
{
    public Guid ItemId { get; } = id;
}

/// <summary>Setting keys owned by the Daily Tracker.</summary>
public static class TrackerSettingKeys
{
    public const string TicketUrlTemplates = "tracker.ticketUrlTemplates";

    /// <summary>v1.15.0: Settings → Time tracking, "Track time per task" (bool, off by default).</summary>
    public const string TimeTracking = "tracker.timeTracking";
}

/// <summary>Item snapshots as JSON, for <see cref="AppliedAction.BeforeJson"/> and <see cref="AppliedAction.AfterJson"/>.</summary>
public static class ItemSnapshots
{
    public static string? Write(Item? item) => item is null ? null : JsonSerializer.Serialize(item);

    public static Item? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<Item>(json);
}
