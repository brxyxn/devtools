using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevTools.Data.Tests;

/// <summary>Startup migration and backups, on real files in a temporary folder.</summary>
public sealed class DatabaseStartupTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DataOptions _options = new(Path.Combine(Path.GetTempPath(), "devtools-tests-" + Guid.NewGuid().ToString("N")), "0.1.0");
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
    private readonly DatabaseMaintenance _maintenance;
    private readonly DatabaseInitializer _initializer;

    public DatabaseStartupTests()
    {
        _maintenance = new DatabaseMaintenance(_options, _clock);
        var factory = new FileDbFactory(_options);
        _initializer = new DatabaseInitializer(_options, factory, _maintenance, NullLogger<DatabaseInitializer>.Instance);
    }

    public void Dispose()
    {
        // Pooled connections keep the file open; release them so the folder can be deleted.
        SqliteConnection.ClearAllPools();
        Directory.Delete(_options.Directory, recursive: true);
    }

    private string[] BackupFiles() => Directory.GetFiles(_options.Directory, "devtools.db.bak-*");

    [Fact]
    public async Task A_new_database_is_created_and_migrated_without_a_backup()
    {
        await _initializer.StartAsync(Ct);

        Assert.True(File.Exists(_options.DatabasePath));
        Assert.Empty(BackupFiles());
        Assert.Contains("Setting", Tables(_options.DatabasePath));
    }

    [Fact]
    public async Task An_existing_database_is_backed_up_before_pending_migrations_run()
    {
        Directory.CreateDirectory(_options.Directory);
        Execute(_options.DatabasePath, "CREATE TABLE OldData (Id INTEGER); INSERT INTO OldData VALUES (42);");

        await _initializer.StartAsync(Ct);

        var backup = Assert.Single(BackupFiles());
        Assert.Equal("devtools.db.bak-0.1.0-20261202T100000Z", Path.GetFileName(backup));
        // The backup is the database as it was before migrating: old table, no new ones.
        Assert.Equal(["OldData"], Tables(backup));
        Assert.Contains("ToolState", Tables(_options.DatabasePath));
    }

    [Fact]
    public async Task Nothing_is_backed_up_when_no_migration_is_pending()
    {
        await _initializer.StartAsync(Ct);
        await _initializer.StartAsync(Ct);

        Assert.Empty(BackupFiles());
    }

    [Fact]
    public async Task Back_up_now_keeps_the_newest_five()
    {
        await _initializer.StartAsync(Ct);
        for (var i = 0; i < 7; i++)
        {
            _clock.Now = _clock.Now.AddHours(1);
            _maintenance.BackUp();
        }

        var kept = BackupFiles().Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(5, kept.Length);
        Assert.Equal("devtools.db.bak-0.1.0-20261202T130000Z", kept[0]);
        Assert.Equal("devtools.db.bak-0.1.0-20261202T170000Z", kept[^1]);

        var status = await _maintenance.GetStatusAsync(Ct);
        Assert.Equal(new DateTime(2026, 12, 2, 17, 0, 0, DateTimeKind.Utc), status.LastBackupUtc);
        Assert.True(status.SizeBytes > 0);
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Tables(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%' ORDER BY name";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private sealed class FileDbFactory(DataOptions options) : IDbContextFactory<DevToolsDbContext>
    {
        public DevToolsDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<DevToolsDbContext>().UseSqlite(options.ConnectionString).Options);
    }
}
