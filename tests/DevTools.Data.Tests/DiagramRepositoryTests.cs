using DevTools.Core.Mermaid;

namespace DevTools.Data.Tests;

/// <summary>The <c>Diagram</c> table on a migrated SQLite database: order, unique names, delete + restore, filter.</summary>
public sealed class DiagramRepositoryTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestDatabase _db = new();
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
    private readonly SqliteDiagramRepository _repo;

    public DiagramRepositoryTests() => _repo = new SqliteDiagramRepository(_db, _clock);

    public void Dispose() => _db.Dispose();

    private static Diagram New(string name, string source = "flowchart TD\n  A --> B\n", DiagramTheme theme = DiagramTheme.Match) =>
        new() { Name = name, Source = source, Theme = theme };

    private async Task<Diagram> SaveAtAsync(string name, int minute, string source = "flowchart TD\n")
    {
        _clock.Now = new DateTimeOffset(2026, 12, 2, 9, minute, 0, TimeSpan.Zero);
        var diagram = New(name, source);
        Assert.Equal(DiagramSaveResult.Saved, await _repo.SaveAsync(diagram, Ct));
        return diagram;
    }

    [Fact]
    public async Task Save_assigns_a_v7_id_and_timestamps_and_round_trips_the_theme()
    {
        var diagram = New("checkout-flow", theme: DiagramTheme.Forest);

        Assert.Equal(DiagramSaveResult.Saved, await _repo.SaveAsync(diagram, Ct));

        Assert.Equal(7, diagram.Id.Version);
        Assert.Equal(_clock.Now.UtcDateTime, diagram.CreatedUtc);
        Assert.Equal(_clock.Now.UtcDateTime, diagram.UpdatedUtc);
        var back = (await _repo.GetAsync(diagram.Id, Ct))!;
        Assert.Equal("checkout-flow", back.Name);
        Assert.Equal(DiagramTheme.Forest, back.Theme);
        Assert.Equal(DateTimeKind.Utc, back.UpdatedUtc.Kind);
    }

    [Fact]
    public async Task List_is_newest_change_first_with_kind_from_the_source()
    {
        var a = await SaveAtAsync("auth-sequence", 1, "%% login\nsequenceDiagram\n");
        await SaveAtAsync("orders-er", 2, "erDiagram\n");
        await SaveAtAsync("q1", 3, "gantt\n");

        // Editing the oldest moves it to the top.
        _clock.Now = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero);
        a.Source = "sequenceDiagram\n  A->>B: hi\n";
        await _repo.SaveAsync(a, Ct);

        var list = await _repo.ListAsync(null, Ct);
        Assert.Equal(["auth-sequence", "q1", "orders-er"], list.Select(d => d.Name));
        Assert.Equal([DiagramKind.Sequence, DiagramKind.Gantt, DiagramKind.EntityRelationship], list.Select(d => d.Kind));
        Assert.Equal("ER", list[2].KindLabel);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 1, 0, DateTimeKind.Utc), list[0].CreatedUtc);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 30, 0, DateTimeKind.Utc), list[0].UpdatedUtc);
    }

    [Fact]
    public async Task Names_are_unique_without_regard_to_case()
    {
        await SaveAtAsync("checkout-flow", 1);

        var clash = New("Checkout-Flow");
        Assert.Equal(DiagramSaveResult.NameTaken, await _repo.SaveAsync(clash, Ct));
        Assert.Equal(Guid.Empty, clash.Id);

        // Renaming another diagram onto it is refused too; its row is unchanged.
        var other = await SaveAtAsync("other", 2);
        other.Name = "CHECKOUT-FLOW";
        Assert.Equal(DiagramSaveResult.NameTaken, await _repo.SaveAsync(other, Ct));
        Assert.Equal("other", (await _repo.GetAsync(other.Id, Ct))!.Name);
        Assert.Equal(2, (await _repo.ListAsync(null, Ct)).Count);
    }

    [Fact]
    public async Task Delete_then_restore_keeps_the_id_and_timestamps()
    {
        var diagram = await SaveAtAsync("checkout-flow", 5);
        var deleted = (await _repo.GetAsync(diagram.Id, Ct))!;

        await _repo.DeleteAsync(diagram.Id, Ct);
        Assert.Null(await _repo.GetAsync(diagram.Id, Ct));
        Assert.Empty(await _repo.ListAsync(null, Ct));

        _clock.Now = _clock.Now.AddHours(1);
        Assert.Equal(DiagramSaveResult.Saved, await _repo.RestoreAsync(deleted, Ct));
        var back = (await _repo.GetAsync(diagram.Id, Ct))!;
        Assert.Equal(deleted.CreatedUtc, back.CreatedUtc);
        Assert.Equal(deleted.UpdatedUtc, back.UpdatedUtc);
        Assert.Equal(deleted.Source, back.Source);
    }

    [Fact]
    public async Task Restore_is_refused_when_the_name_was_taken_meanwhile()
    {
        var diagram = await SaveAtAsync("checkout-flow", 5);
        var deleted = (await _repo.GetAsync(diagram.Id, Ct))!;
        await _repo.DeleteAsync(diagram.Id, Ct);
        await SaveAtAsync("Checkout-flow", 6);

        Assert.Equal(DiagramSaveResult.NameTaken, await _repo.RestoreAsync(deleted, Ct));
    }

    [Fact]
    public async Task Filter_is_a_case_insensitive_substring_with_like_wildcards_escaped()
    {
        await SaveAtAsync("checkout-flow", 1);
        await SaveAtAsync("auth_sequence", 2);
        await SaveAtAsync("authXsequence", 3);
        await SaveAtAsync("Payment-States", 4);

        Assert.Equal(["Payment-States", "checkout-flow"], (await _repo.ListAsync("T-", Ct)).Select(d => d.Name));
        Assert.Equal(["auth_sequence"], (await _repo.ListAsync("h_s", Ct)).Select(d => d.Name));
        Assert.Empty(await _repo.ListAsync("100%", Ct));
        Assert.Equal(4, (await _repo.ListAsync("  ", Ct)).Count);
    }

    [Fact]
    public async Task Long_sources_are_listed_by_their_head()
    {
        var big = "flowchart TD\n" + string.Concat(Enumerable.Repeat("  A --> B\n", 20_000));
        await SaveAtAsync("big", 1, big);

        var row = Assert.Single(await _repo.ListAsync(null, Ct));
        Assert.Equal(DiagramKind.Flowchart, row.Kind);
        Assert.Equal(big, (await _repo.GetAsync(row.Id, Ct))!.Source);
    }
}
