namespace DevTools.Core.Tracker;

/// <summary>Persistence for items and captures. Implemented on SQLite in DevTools.Data; in memory in tests.</summary>
// DEV NOTE: the repository pattern: business code talks to this interface, never to EF directly, so the rules in
// TrackerService can be unit-tested with an in-memory fake. Same as defining a small `type Store interface` in Go
// next to the code that consumes it.
public interface ITrackerStore
{
    /// <summary>The item, including soft-deleted ones (Undo needs them), or null.</summary>
    Task<Item?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Items matching <paramref name="query"/>, never soft-deleted ones, ordered by day, then <see cref="Item.SortOrder"/>.</summary>
    Task<IReadOnlyList<Item>> QueryAsync(ItemQuery query, CancellationToken ct = default);

    /// <summary>Inserts or replaces the item (all fields).</summary>
    Task SaveAsync(Item item, CancellationToken ct = default);

    /// <summary>Saves several items in one transaction (reordering, "Move all to today").</summary>
    Task SaveAllAsync(IEnumerable<Item> items, CancellationToken ct = default);

    /// <summary>
    /// v1.15.0: saves items and time entries in one transaction, so a status change and its clock change are written
    /// together or not at all (a crash can't leave a Doing item without a running clock, or the opposite).
    /// </summary>
    Task SaveWithTimeAsync(IReadOnlyCollection<Item> items, TimeEntryChanges time, CancellationToken ct = default);

    /// <summary>v1.15.0: time entries matching <paramref name="query"/>, oldest first; never those of soft-deleted items.</summary>
    Task<IReadOnlyList<TimeEntry>> TimeEntriesAsync(TimeEntryQuery query, CancellationToken ct = default);

    Task<CaptureMessage?> GetCaptureAsync(Guid id, CancellationToken ct = default);

    /// <summary>Captures of one day, oldest first, with their actions.</summary>
    Task<IReadOnlyList<CaptureMessage>> CapturesAsync(DateOnly day, CancellationToken ct = default);

    /// <summary>Inserts or replaces the capture and all of its actions.</summary>
    Task SaveCaptureAsync(CaptureMessage capture, CancellationToken ct = default);
}

/// <summary>Filters for <see cref="ITrackerStore.QueryAsync"/>. Every set filter must match.</summary>
/// <param name="Day">Only items on this day.</param>
/// <param name="From">Only items on or after this day.</param>
/// <param name="To">Only items on or before this day.</param>
/// <param name="OpenOnly">Only items that are not done.</param>
/// <param name="Limit">At most this many (after ordering).</param>
// DEV NOTE: `with` expressions copy a record changing some properties: `ItemQuery.All with { OpenOnly = true }`
// (TS: `{ ...all, openOnly: true }`).
public sealed record ItemQuery(DateOnly? Day = null, DateOnly? From = null, DateOnly? To = null, bool OpenOnly = false, int? Limit = null)
{
    public static ItemQuery All { get; } = new();
}
