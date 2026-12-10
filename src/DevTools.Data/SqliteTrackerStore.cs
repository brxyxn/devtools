using DevTools.Core.Tracker;
using Microsoft.EntityFrameworkCore;

namespace DevTools.Data;

/// <summary><see cref="ITrackerStore"/> on the SQLite <c>Item</c>, <c>CaptureMessage</c> and <c>AppliedAction</c> tables.</summary>
// DEV NOTE: like the other stores, a singleton that opens a short-lived DbContext per call. Items are returned
// untracked (AsNoTracking), so callers may change them freely; SaveAsync then decides between INSERT and UPDATE.
public sealed class SqliteTrackerStore(IDbContextFactory<DevToolsDbContext> dbFactory) : ITrackerStore
{
    public async Task<Item?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
    }

    public async Task<IReadOnlyList<Item>> QueryAsync(ItemQuery query, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // DEV NOTE: IQueryable is built up step by step and only becomes SQL when enumerated (ToListAsync), so
        // optional filters are just `if`s — like composing a query builder (squirrel in Go, Kysely in TS).
        IQueryable<Item> items = db.Items.AsNoTracking().Where(i => i.DeletedUtc == null);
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

        return await items.ToListAsync(ct);
    }

    public Task SaveAsync(Item item, CancellationToken ct = default) => SaveAllAsync([item], ct);

    public async Task SaveAllAsync(IEnumerable<Item> items, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var item in items)
        {
            await UpsertAsync(db.Items, item, i => i.Id == item.Id, ct);
        }

        // DEV NOTE: one SaveChanges = one transaction for the whole batch (all rows or none).
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveWithTimeAsync(IReadOnlyCollection<Item> items, TimeEntryChanges time, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var item in items)
        {
            await UpsertAsync(db.Items, item, i => i.Id == item.Id, ct);
        }

        foreach (var entry in time.Save)
        {
            await UpsertAsync(db.TimeEntries, entry.Clone(), e => e.Id == entry.Id, ct);
        }

        if (time.Delete.Count > 0)
        {
            // DEV NOTE: loaded and removed through the change tracker (not ExecuteDelete, which runs at once), so the
            // delete is part of the one SaveChanges below.
            db.TimeEntries.RemoveRange(await db.TimeEntries.Where(e => time.Delete.Contains(e.Id)).ToListAsync(ct));
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<TimeEntry>> TimeEntriesAsync(TimeEntryQuery query, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Time of a soft-deleted item is hidden with it; Undo of the delete brings both back.
        IQueryable<TimeEntry> entries = db.TimeEntries.AsNoTracking()
            .Where(e => db.Items.Any(i => i.Id == e.ItemId && i.DeletedUtc == null));
        if (query.ItemIds is { } ids)
        {
            var list = ids.ToList();
            entries = entries.Where(e => list.Contains(e.ItemId));
        }

        if (query.RunningOnly)
        {
            entries = entries.Where(e => e.Kind == TimeEntryKind.Clock && e.EndUtc == null);
        }
        else if (query is { FromUtc: { } from, ToUtc: { } to, FromDay: { } firstDay, ToDay: { } lastDay })
        {
            entries = entries.Where(e =>
                (e.Kind == TimeEntryKind.Clock && e.StartUtc < to && (e.EndUtc == null || e.EndUtc > from)) ||
                (e.Kind == TimeEntryKind.Correction && e.Day >= firstDay && e.Day <= lastDay));
        }
        else if (query.FromUtc is not null || query.FromDay is not null)
        {
            throw new ArgumentException("A time range needs FromUtc, ToUtc, FromDay and ToDay together.", nameof(query));
        }

        return await entries.OrderBy(e => e.StartUtc).ToListAsync(ct);
    }

    public async Task<CaptureMessage?> GetCaptureAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // DEV NOTE: Include loads the related rows in the same query (a JOIN), like a GORM Preload.
        var capture = await db.Captures.AsNoTracking().Include(c => c.Actions).FirstOrDefaultAsync(c => c.Id == id, ct);
        capture?.Actions.Sort((a, b) => a.Index.CompareTo(b.Index));
        return capture;
    }

    public async Task<IReadOnlyList<CaptureMessage>> CapturesAsync(DateOnly day, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var captures = await db.Captures.AsNoTracking().Include(c => c.Actions)
            .Where(c => c.Day == day).OrderBy(c => c.CreatedUtc).ToListAsync(ct);
        foreach (var capture in captures)
        {
            capture.Actions.Sort((a, b) => a.Index.CompareTo(b.Index));
        }

        return captures;
    }

    public async Task SaveCaptureAsync(CaptureMessage capture, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // The capture row without its actions, then the actions replaced as a set: simpler than diffing a list.
        var row = new CaptureMessage
        {
            Id = capture.Id,
            Day = capture.Day,
            Source = capture.Source,
            Text = capture.Text,
            Provider = capture.Provider,
            Model = capture.Model,
            CreatedUtc = capture.CreatedUtc,
            ResponseText = capture.ResponseText,
            ErrorText = capture.ErrorText,
            RetryAfterSeconds = capture.RetryAfterSeconds,
            Error = capture.Error,
            State = capture.State,
            StopResolution = capture.StopResolution,
            QuestionsJson = capture.QuestionsJson,
            AnswersJson = capture.AnswersJson,
        };
        await UpsertAsync(db.Captures, row, c => c.Id == capture.Id, ct);
        await db.SaveChangesAsync(ct);

        await db.AppliedActions.Where(a => a.CaptureId == capture.Id).ExecuteDeleteAsync(ct);
        db.AppliedActions.AddRange(capture.Actions.Select(a => new AppliedAction
        {
            CaptureId = capture.Id,
            Index = a.Index,
            FunctionName = a.FunctionName,
            ItemId = a.ItemId,
            State = a.State,
            BeforeJson = a.BeforeJson,
            AfterJson = a.AfterJson,
            UndoneUtc = a.UndoneUtc,
            Detail = a.Detail,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // Attaches the entity as new (INSERT) or changed (UPDATE all columns) depending on whether the row exists.
    private static async Task UpsertAsync<T>(DbSet<T> set, T entity, System.Linq.Expressions.Expression<Func<T, bool>> exists, CancellationToken ct)
        where T : class
    {
        if (await set.AsNoTracking().AnyAsync(exists, ct))
        {
            set.Update(entity);
        }
        else
        {
            set.Add(entity);
        }
    }
}
