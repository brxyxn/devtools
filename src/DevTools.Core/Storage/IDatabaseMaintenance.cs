namespace DevTools.Core.Storage;

/// <summary>What Settings → Data shows and does: size, backups, opening the data folder.</summary>
public interface IDatabaseMaintenance
{
    Task<DatabaseStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Copies the live database next to it as <c>devtools.db.bak-&lt;version&gt;-&lt;UTC time&gt;</c> and keeps the newest <see cref="DatabaseStatus.BackupsKept"/>.</summary>
    Task<DatabaseBackup> BackUpAsync(CancellationToken ct = default);

    /// <summary>Opens the data folder in Explorer / Finder. Only meaningful in the desktop app, where server and user share a machine.</summary>
    void OpenFolder();
}

/// <param name="DatabasePath">Full path of the SQLite file.</param>
/// <param name="SizeBytes">Size of the database (main file plus write-ahead log), 0 before it exists.</param>
/// <param name="LastBackupUtc">When the newest backup was written, or null if there is none.</param>
public sealed record DatabaseStatus(string DatabasePath, long SizeBytes, DateTime? LastBackupUtc)
{
    /// <summary>Backups older than the newest five are deleted after each new backup.</summary>
    public const int BackupsKept = 5;
}

/// <param name="Path">Full path of the backup file.</param>
/// <param name="CreatedUtc">When it was written.</param>
public sealed record DatabaseBackup(string Path, DateTime CreatedUtc);
