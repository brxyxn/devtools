using System.Collections.Concurrent;
using DevTools.Core.Mermaid;

namespace DevTools.Tests.Shared;

/// <summary>
/// <see cref="IDiagramRepository"/> in a dictionary, with the SQLite repository's rules: names are unique ignoring
/// case, the list is newest change first, results are copies, Restore puts a row back as it was.
/// </summary>
public sealed class InMemoryDiagramRepository(TimeProvider clock) : IDiagramRepository
{
    private readonly ConcurrentDictionary<Guid, Diagram> _rows = new();

    /// <summary>Every stored diagram, as copies.</summary>
    public IReadOnlyList<Diagram> Diagrams => [.. _rows.Values.Select(d => d.Clone())];

    /// <summary>Adds a row directly, for tests that start with saved diagrams.</summary>
    public Diagram Seed(string name, string source, DateTime? updatedUtc = null, DiagramTheme theme = DiagramTheme.Match)
    {
        var at = updatedUtc ?? clock.GetUtcNow().UtcDateTime;
        var diagram = new Diagram { Id = Guid.NewGuid(), Name = name, Source = source, Theme = theme, CreatedUtc = at, UpdatedUtc = at };
        _rows[diagram.Id] = diagram.Clone();
        return diagram;
    }

    public Task<IReadOnlyList<DiagramSummary>> ListAsync(string? filter = null, CancellationToken ct = default)
    {
        IReadOnlyList<DiagramSummary> list =
        [
            .. _rows.Values
                .Where(d => string.IsNullOrEmpty(filter) || d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.UpdatedUtc)
                .Select(d =>
                {
                    var kind = MermaidSource.DetectKind(d.Source);
                    return new DiagramSummary(d.Id, d.Name, kind, MermaidSource.KindLabel(d.Source), d.Theme, d.CreatedUtc, d.UpdatedUtc);
                }),
        ];
        return Task.FromResult(list);
    }

    public Task<Diagram?> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_rows.TryGetValue(id, out var d) ? d.Clone() : null);

    public Task<DiagramSaveResult> SaveAsync(Diagram diagram, CancellationToken ct = default)
    {
        if (NameTaken(diagram))
        {
            return Task.FromResult(DiagramSaveResult.NameTaken);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (diagram.Id == Guid.Empty || !_rows.ContainsKey(diagram.Id))
        {
            diagram.Id = diagram.Id == Guid.Empty ? Guid.CreateVersion7() : diagram.Id;
            diagram.CreatedUtc = now;
        }

        diagram.UpdatedUtc = now;
        _rows[diagram.Id] = diagram.Clone();
        return Task.FromResult(DiagramSaveResult.Saved);
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        _rows.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<DiagramSaveResult> RestoreAsync(Diagram diagram, CancellationToken ct = default)
    {
        if (NameTaken(diagram))
        {
            return Task.FromResult(DiagramSaveResult.NameTaken);
        }

        _rows[diagram.Id] = diagram.Clone();
        return Task.FromResult(DiagramSaveResult.Saved);
    }

    private bool NameTaken(Diagram diagram) =>
        _rows.Values.Any(d => d.Id != diagram.Id && string.Equals(d.Name, diagram.Name, StringComparison.OrdinalIgnoreCase));
}
