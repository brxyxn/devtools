using System.Text.Json;
using DevTools.Core.Mermaid;
using DevTools.Core.Tracker;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevTools.Data;

/// <summary>The app's one database. Table names are singular, as in the specs (<c>Setting</c>, <c>ToolState</c>, <c>Secret</c>).</summary>
// DEV NOTE: a DbContext is a unit of work over one connection: it tracks the entities you load, and
// SaveChangesAsync writes what changed in one transaction. It is NOT thread-safe and is meant to be short-lived,
// so the stores ask an IDbContextFactory for a fresh one per operation (Go: open a *sql.Tx per call rather than
// sharing one). `DbContextOptions` carries the provider and connection string chosen at registration.
public sealed class DevToolsDbContext(DbContextOptions<DevToolsDbContext> options) : DbContext(options)
{
    // DEV NOTE: `=> Set<T>()` is an expression-bodied property; each read returns the table's query root, the
    // starting point for LINQ queries (`db.Settings.Where(...)`), which EF translates to SQL.
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<ToolState> ToolStates => Set<ToolState>();
    public DbSet<Secret> Secrets => Set<Secret>();

    // Daily Tracker (v1.0.0). The classes are Core's domain types; the mapping below is the only EF-specific part.
    public DbSet<Item> Items => Set<Item>();
    public DbSet<CaptureMessage> Captures => Set<CaptureMessage>();
    public DbSet<AppliedAction> AppliedActions => Set<AppliedAction>();

    // Time tracking (v1.15.0): clock sessions and corrections per item.
    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();

    // Mermaid Editor (v1.9.0): saved diagrams. Core's Diagram class, mapped below.
    public DbSet<Diagram> Diagrams => Set<Diagram>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Setting>(e =>
        {
            e.ToTable("Setting");
            e.HasKey(s => s.Key);
        });

        modelBuilder.Entity<ToolState>(e =>
        {
            e.ToTable("ToolState");
            // DEV NOTE: an anonymous object `new { a, b }` declares a composite key: PRIMARY KEY (ToolId, Key).
            e.HasKey(s => new { s.ToolId, s.Key });
        });

        modelBuilder.Entity<Secret>(e =>
        {
            e.ToTable("Secret");
            e.HasKey(s => s.Key);
        });

        modelBuilder.Entity<Item>(e =>
        {
            e.ToTable("Item");
            e.HasKey(i => i.Id);
            // DEV NOTE: enums as text ("Doing", not 1) keep the database readable and survive reordering the enum.
            e.Property(i => i.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(i => i.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(i => i.Title).HasMaxLength(TrackerService.MaxTitleLength);
            // A list has no SQLite column type: store it as a JSON array in one text column. The comparer tells EF
            // how to notice that the list changed (by content, not by reference).
            e.Property(i => i.Tags).HasConversion(
                tags => JsonSerializer.Serialize(tags, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>(),
                new ValueComparer<List<string>>(
                    (a, b) => (a ?? new List<string>()).SequenceEqual(b ?? new List<string>()),
                    list => list.Aggregate(0, (hash, tag) => HashCode.Combine(hash, tag.GetHashCode(StringComparison.Ordinal))),
                    list => list.ToList()));
            e.Ignore(i => i.IsOpen);
            // The views ask "items on day X" and "open items before today".
            e.HasIndex(i => new { i.Day, i.SortOrder });
        });

        modelBuilder.Entity<CaptureMessage>(e =>
        {
            e.ToTable("CaptureMessage");
            e.HasKey(c => c.Id);
            e.Property(c => c.Source).HasConversion<string>().HasMaxLength(16);
            e.Property(c => c.State).HasConversion<string>().HasMaxLength(16);
            e.Property(c => c.Error).HasConversion<string>().HasMaxLength(16);
            // v1.11.0: nullable, so existing rows need no value (NULL = "not asked / still open").
            e.Property(c => c.StopResolution).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(c => c.Day);
            // DEV NOTE: a one-to-many relationship: AppliedAction.CaptureId is the foreign key, and deleting a capture
            // deletes its actions (ON DELETE CASCADE).
            e.HasMany(c => c.Actions).WithOne().HasForeignKey(a => a.CaptureId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppliedAction>(e =>
        {
            e.ToTable("AppliedAction");
            e.HasKey(a => new { a.CaptureId, a.Index });
            e.Property(a => a.FunctionName).HasMaxLength(32);
            e.Property(a => a.State).HasConversion<string>().HasMaxLength(24);
        });

        modelBuilder.Entity<TimeEntry>(e =>
        {
            e.ToTable("TimeEntry");
            e.HasKey(t => t.Id);
            e.Property(t => t.Kind).HasConversion<string>().HasMaxLength(16);
            e.Ignore(t => t.IsRunning);
            // DEV NOTE: a foreign key without a navigation property on either side: HasOne<Item>() names the principal
            // type only. Hard-deleting an item (never done today; items are soft-deleted) would delete its time too.
            e.HasOne<Item>().WithMany().HasForeignKey(t => t.ItemId).OnDelete(DeleteBehavior.Cascade);
            // "Is this item's clock running?" = WHERE ItemId = ? AND EndUtc IS NULL.
            e.HasIndex(t => new { t.ItemId, t.EndUtc });
        });

        modelBuilder.Entity<Diagram>(e =>
        {
            e.ToTable("Diagram");
            e.HasKey(d => d.Id);
            // DEV NOTE: COLLATE NOCASE makes SQLite compare the column without regard to (ASCII) case, so the unique
            // index refuses "Checkout-Flow" next to "checkout-flow" — the database enforces the rule, not only the UI.
            e.Property(d => d.Name).HasMaxLength(DiagramNames.MaxLength).UseCollation("NOCASE");
            e.HasIndex(d => d.Name).IsUnique();
            // Stored as "match", "forest" … (the spec's values), not the enum's capitalised names.
            e.Property(d => d.Theme).HasMaxLength(16).HasConversion(
                theme => theme.ToString().ToLowerInvariant(),
                text => Enum.Parse<DiagramTheme>(text, true));
            // The drawer lists diagrams by last change.
            e.HasIndex(d => d.UpdatedUtc);
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no date type: EF stores DateTime as text and reads it back with Kind = Unspecified. Every
        // DateTime here is UTC (ARCHITECTURE.md), so mark it as UTC on the way out.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    // DEV NOTE: a ValueConverter is a pair of expressions EF applies when writing (model → column) and reading
    // (column → model). Like implementing Go's driver.Valuer and sql.Scanner for a custom type.
    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        toDb => toDb.Kind == DateTimeKind.Utc ? toDb : toDb.ToUniversalTime(),
        fromDb => DateTime.SpecifyKind(fromDb, DateTimeKind.Utc));
}

/// <summary>Lets <c>dotnet ef migrations add</c> build the context without starting the app.</summary>
// DEV NOTE: the `dotnet ef` tool looks for an IDesignTimeDbContextFactory in the project. Without one it would
// try to boot a host to find the DbContext registration. The connection string is never opened when adding a
// migration; it only tells EF which provider (SQLite) to generate SQL for.
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<DevToolsDbContext>
{
    public DevToolsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<DevToolsDbContext>().UseSqlite("Data Source=devtools.design.db").Options);
}
