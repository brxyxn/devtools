using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTools.Data;

/// <summary>
/// At startup: creates the data folder, backs up an existing database when migrations are pending, then applies
/// them. If the backup fails the app does not start, so a migration never runs without a copy to go back to.
/// </summary>
// DEV NOTE: an IHostedService is code the host runs on start and stop (Go: work you do in main() before
// http.ListenAndServe). Hosted services start *before* Kestrel accepts requests, so no page can read the database
// before it is migrated. Registered with AddHostedService in AddDevToolsData.
public sealed class DatabaseInitializer(
    DataOptions options,
    IDbContextFactory<DevToolsDbContext> dbFactory,
    DatabaseMaintenance maintenance,
    ILogger<DatabaseInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(options.Directory);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // Checked before EF touches the file: opening a connection creates an empty database, which would then
        // look like "existing database, back it up".
        if (File.Exists(options.DatabasePath))
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0)
            {
                var backup = maintenance.BackUp();
                logger.LogInformation("Backed up the database to {Backup} before applying {Migrations}", backup.Path, string.Join(", ", pending));
            }
        }

        // DEV NOTE: MigrateAsync creates the database if needed and runs every migration not yet listed in the
        // __EFMigrationsHistory table, each in a transaction. Like golang-migrate's `up`, built into the ORM.
        await db.Database.MigrateAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
