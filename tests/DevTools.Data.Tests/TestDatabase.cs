using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DevTools.Data.Tests;

/// <summary>
/// A migrated SQLite database that lives in memory for one test. Each context the stores create shares the same
/// open connection, so they all see the same data.
/// </summary>
// DEV NOTE: an in-memory SQLite database exists only while its connection is open, so this class holds the
// connection and closes it in Dispose. xUnit calls Dispose after each test, like t.Cleanup in Go.
public sealed class TestDatabase : IDbContextFactory<DevToolsDbContext>, IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<DevToolsDbContext> _options;

    public TestDatabase()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<DevToolsDbContext>().UseSqlite(_connection).Options;
        // Real migrations, not EnsureCreated, so the tests also prove the migration builds the schema.
        using var db = CreateDbContext();
        db.Database.Migrate();
    }

    public DevToolsDbContext CreateDbContext() => new(_options);

    public void Dispose() => _connection.Dispose();
}

/// <summary>A clock stuck at one moment, so UpdatedUtc can be asserted exactly.</summary>
// DEV NOTE: TimeProvider is an abstract class; overriding GetUtcNow is all a fake needs (Go: a `now` func field).
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
