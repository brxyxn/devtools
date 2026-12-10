using System.Diagnostics;
using DevTools.Core.Storage;
using Microsoft.Data.Sqlite;

namespace DevTools.Data;

/// <summary>Where the data lives and which app version is writing it. Registered once by the host.</summary>
/// <param name="Directory">Data folder, from <see cref="DataPaths.ResolveDataDirectory"/>.</param>
/// <param name="AppVersion">Product version, used in backup file names: "0.1.0".</param>
public sealed record DataOptions(string Directory, string AppVersion)
{
    public string DatabasePath => DataPaths.DatabasePath(Directory);

    /// <summary>Data Protection key ring (encrypts <see cref="Secret"/> rows). Losing it makes stored secrets unreadable.</summary>
    public string KeysDirectory => Path.Combine(Directory, "keys");

    // DEV NOTE: SqliteConnectionStringBuilder quotes the path correctly (spaces, semicolons), like url.Values in Go
    // instead of building a query string by hand.
    public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString();
}

/// <summary>Backups, size and the data folder, for startup migration and Settings → Data.</summary>
public sealed class DatabaseMaintenance(DataOptions options, TimeProvider clock) : IDatabaseMaintenance
{
    private string BackupPattern => $"{DataPaths.DatabaseFileName}.bak-*";

    public Task<DatabaseStatus> GetStatusAsync(CancellationToken ct = default)
    {
        // EF Core creates SQLite databases in WAL mode: recent writes sit in devtools.db-wal until SQLite folds them
        // into the main file (a "checkpoint"), so the real size is both files together.
        var size = new[] { options.DatabasePath, options.DatabasePath + "-wal" }
            .Select(path => new FileInfo(path))
            .Where(file => file.Exists)
            .Sum(file => file.Length);
        var lastBackup = Backups().FirstOrDefault()?.LastWriteTimeUtc;
        return Task.FromResult(new DatabaseStatus(options.DatabasePath, size, lastBackup));
    }

    // DEV NOTE: Task.Run moves the blocking file copy to a thread-pool thread so the UI's async call does not hold
    // the circuit's thread meanwhile (Go: `go backUp()` and wait on a channel).
    public Task<DatabaseBackup> BackUpAsync(CancellationToken ct = default) => Task.Run(BackUp, ct);

    /// <summary>Copies the database with SQLite's online backup, then deletes all but the newest <see cref="DatabaseStatus.BackupsKept"/> backups.</summary>
    /// <remarks>
    /// The online backup API (not File.Copy) gives a consistent copy even while other connections are open or
    /// writing, so "Back up now" is safe while the app runs.
    /// </remarks>
    public DatabaseBackup BackUp()
    {
        var created = clock.GetUtcNow().UtcDateTime;
        var path = Path.Combine(options.Directory, $"{DataPaths.DatabaseFileName}.bak-{options.AppVersion}-{created:yyyyMMdd'T'HHmmss'Z'}");

        // DEV NOTE: Pooling=False closes the files for real on Dispose. With pooling (the default) Microsoft.Data.Sqlite
        // keeps the handle open for reuse, and the backup file could not be moved or deleted while the app runs.
        using (var source = Open(options.DatabasePath, SqliteOpenMode.ReadOnly))
        using (var target = Open(path, SqliteOpenMode.ReadWriteCreate))
        {
            source.BackupDatabase(target);
        }

        // Set explicitly so ordering does not depend on the file system's timestamp resolution.
        File.SetLastWriteTimeUtc(path, created);

        foreach (var old in Backups().Skip(DatabaseStatus.BackupsKept))
        {
            old.Delete();
        }

        return new DatabaseBackup(path, created);
    }

    public void OpenFolder()
    {
        Directory.CreateDirectory(options.Directory);
        // DEV NOTE: UseShellExecute=true asks the OS to "open" the path as if double-clicked: Explorer on Windows,
        // Finder on macOS (`open`), the file manager on Linux (`xdg-open`).
        Process.Start(new ProcessStartInfo(options.Directory) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Backup files, newest first.</summary>
    private IEnumerable<FileInfo> Backups() =>
        Directory.Exists(options.Directory)
            ? new DirectoryInfo(options.Directory).GetFiles(BackupPattern).OrderByDescending(f => f.LastWriteTimeUtc)
            : [];

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
