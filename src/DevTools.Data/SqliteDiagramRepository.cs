using DevTools.Core.Mermaid;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DevTools.Data;

/// <summary><see cref="IDiagramRepository"/> on the SQLite <c>Diagram</c> table.</summary>
// DEV NOTE: like the other stores, a singleton that opens a short-lived DbContext per call. TimeProvider is the
// injectable clock (tests pass a fixed one), the same idea as passing `now func() time.Time` to a Go repository.
public sealed class SqliteDiagramRepository(IDbContextFactory<DevToolsDbContext> dbFactory, TimeProvider time) : IDiagramRepository
{
    // The drawer only needs the header line to name the kind; the first characters are plenty (front matter included).
    private const int HeadChars = 2000;

    public async Task<IReadOnlyList<DiagramSummary>> ListAsync(string? filter = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        IQueryable<Diagram> diagrams = db.Diagrams.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filter))
        {
            // DEV NOTE: EF.Functions.Like becomes SQL LIKE, which SQLite compares without regard to ASCII case. % and _
            // in the filter are escaped so "a_b" means the characters, not "a, any one character, b".
            var pattern = "%" + filter.Trim().Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal)
                .Replace("_", @"\_", StringComparison.Ordinal) + "%";
            diagrams = diagrams.Where(d => EF.Functions.Like(d.Name, pattern, @"\"));
        }

        // DEV NOTE: Select runs in SQL: only these columns (and the first 2,000 characters of Source, via substr) are
        // read, not every diagram's whole source. The kind is then worked out in memory.
        var rows = await diagrams
            .OrderByDescending(d => d.UpdatedUtc)
            .Select(d => new { d.Id, d.Name, d.Theme, d.CreatedUtc, d.UpdatedUtc, Head = d.Source.Substring(0, HeadChars) })
            .ToListAsync(ct);

        return rows.Select(r => new DiagramSummary(r.Id, r.Name, MermaidSource.DetectKind(r.Head), MermaidSource.KindLabel(r.Head), r.Theme,
            r.CreatedUtc, r.UpdatedUtc)).ToList();
    }

    public async Task<Diagram?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Diagrams.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    public async Task<DiagramSaveResult> SaveAsync(Diagram diagram, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var row = diagram.Id == Guid.Empty ? null : await db.Diagrams.FirstOrDefaultAsync(d => d.Id == diagram.Id, ct);
        if (row is null)
        {
            // DEV NOTE: Guid.CreateVersion7 (.NET 9+) puts the time first, so ids sort by creation (see v1.5.0).
            row = diagram.Clone();
            row.Id = diagram.Id == Guid.Empty ? Guid.CreateVersion7(time.GetUtcNow()) : diagram.Id;
            row.CreatedUtc = now;
            db.Diagrams.Add(row);
        }
        else
        {
            row.Name = diagram.Name;
            row.Source = diagram.Source;
            row.Theme = diagram.Theme;
        }

        row.UpdatedUtc = now;
        if (!await TrySaveAsync(db, ct))
        {
            return DiagramSaveResult.NameTaken;
        }

        (diagram.Id, diagram.CreatedUtc, diagram.UpdatedUtc) = (row.Id, row.CreatedUtc, row.UpdatedUtc);
        return DiagramSaveResult.Saved;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // DEV NOTE: ExecuteDeleteAsync sends one DELETE … WHERE without loading the row first.
        await db.Diagrams.Where(d => d.Id == id).ExecuteDeleteAsync(ct);
    }

    public async Task<DiagramSaveResult> RestoreAsync(Diagram diagram, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Diagrams.AnyAsync(d => d.Id == diagram.Id, ct))
        {
            return DiagramSaveResult.Saved;
        }

        db.Diagrams.Add(diagram.Clone());
        return await TrySaveAsync(db, ct) ? DiagramSaveResult.Saved : DiagramSaveResult.NameTaken;
    }

    // False when the unique name index refused the write (another diagram has the name).
    private static async Task<bool> TrySaveAsync(DevToolsDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // DEV NOTE: 19 is SQLITE_CONSTRAINT. An exception filter (`when`) only catches what matches, so any other
            // failure still surfaces — the closest C# gets to Go's `if errors.Is(err, ErrNameTaken)`.
            return false;
        }
    }
}
