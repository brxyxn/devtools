using System.Collections.Concurrent;
using DevTools.Core.Tracker;

namespace DevTools.Tests.Shared;

/// <summary>
/// <see cref="ITrackerStore"/> in dictionaries, with the same rules as the SQLite store (soft-deleted items are hidden
/// from queries, results are copies, ordering by day then sort order). Shared by the Core, AI and UI tests.
/// </summary>
// DEV NOTE: this file is compiled into several test projects through a <Compile Include="..\Shared\…" /> link
// instead of a separate library — like symlinking a test helper into several Go packages' testdata.
public sealed class InMemoryTrackerStore : ITrackerStore
{
    private readonly ConcurrentDictionary<Guid, Item> _items = new();
    private readonly ConcurrentDictionary<Guid, CaptureMessage> _captures = new();
    private readonly ConcurrentDictionary<Guid, TimeEntry> _time = new();

    /// <summary>Every stored time entry (of deleted items too), as copies.</summary>
    public IReadOnlyList<TimeEntry> TimeEntries => [.. _time.Values.OrderBy(e => e.StartUtc).Select(e => e.Clone())];

    /// <summary>Puts entries straight into the store (test setup: "worked 2h yesterday").</summary>
    public void AddTime(params TimeEntry[] entries)
    {
        foreach (var entry in entries)
        {
            _time[entry.Id == Guid.Empty ? entry.Id = Guid.NewGuid() : entry.Id] = entry.Clone();
        }
    }

    /// <summary>Every stored item (soft-deleted included), as copies.</summary>
    public IReadOnlyList<Item> Items => [.. _items.Values.Select(i => i.Clone())];

    public Task<Item?> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_items.TryGetValue(id, out var item) ? item.Clone() : null);

    public Task<IReadOnlyList<Item>> QueryAsync(ItemQuery query, CancellationToken ct = default)
    {
        IEnumerable<Item> items = _items.Values.Where(i => i.DeletedUtc is null);
        if (query.Day is { } day)
        {
            items = items.Where(i => i.Day == day);
        }

        if (query.From is { } from)
        {
            items = items.Where(i => i.Day >= from);
        }

        if (query.To is { } to)
        {
            items = items.Where(i => i.Day <= to);
        }

        if (query.OpenOnly)
        {
            items = items.Where(i => i.Status != ItemStatus.Done);
        }

        items = items.OrderBy(i => i.Day).ThenBy(i => i.SortOrder).ThenBy(i => i.CreatedUtc);
        if (query.Limit is { } limit)
        {
            items = items.Take(limit);
        }

        return Task.FromResult<IReadOnlyList<Item>>([.. items.Select(i => i.Clone())]);
    }

    public Task SaveAsync(Item item, CancellationToken ct = default)
    {
        _items[item.Id] = item.Clone();
        return Task.CompletedTask;
    }

    public async Task SaveAllAsync(IEnumerable<Item> items, CancellationToken ct = default)
    {
        foreach (var item in items)
        {
            await SaveAsync(item, ct);
        }
    }

    public async Task SaveWithTimeAsync(IReadOnlyCollection<Item> items, TimeEntryChanges time, CancellationToken ct = default)
    {
        await SaveAllAsync(items, ct);
        foreach (var entry in time.Save)
        {
            _time[entry.Id] = entry.Clone();
        }

        foreach (var id in time.Delete)
        {
            _time.TryRemove(id, out _);
        }
    }

    public Task<IReadOnlyList<TimeEntry>> TimeEntriesAsync(TimeEntryQuery query, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TimeEntry>>([.. _time.Values
            .Where(e => _items.TryGetValue(e.ItemId, out var item) && item.DeletedUtc is null && query.Matches(e))
            .OrderBy(e => e.StartUtc)
            .Select(e => e.Clone())]);

    public Task<CaptureMessage?> GetCaptureAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_captures.TryGetValue(id, out var c) ? CaptureCopies.Copy(c) : null);

    public Task<IReadOnlyList<CaptureMessage>> CapturesAsync(DateOnly day, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CaptureMessage>>(
            [.. _captures.Values.Where(c => c.Day == day).OrderBy(c => c.CreatedUtc).Select(CaptureCopies.Copy)]);

    public Task SaveCaptureAsync(CaptureMessage capture, CancellationToken ct = default)
    {
        _captures[capture.Id] = CaptureCopies.Copy(capture);
        return Task.CompletedTask;
    }
}
