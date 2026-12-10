using DevTools.Core.Mermaid;
using DevTools.Core.Settings;
using DevTools.Core.Storage;
using DevTools.Core.Tracker;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.Data;

/// <summary>DI registrations for the database and the stores built on it.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>SQLite database, startup backup + migration, settings / tool state / secret stores, Data Protection keys.</summary>
    public static IServiceCollection AddDevToolsData(this IServiceCollection services, DataOptions options)
    {
        services.TryAddSingleton(options);
        // DEV NOTE: TimeProvider is .NET's injectable clock (Go: passing a `now func() time.Time`). Tests swap in
        // a fixed time; the app uses the real one.
        services.TryAddSingleton(TimeProvider.System);

        // DEV NOTE: a *factory* rather than AddDbContext: Blazor Server components and singletons live much longer
        // than one request, and a DbContext must not be shared across concurrent calls. The factory is a singleton
        // that creates a fresh context whenever asked.
        services.AddDbContextFactory<DevToolsDbContext>(db => db.UseSqlite(options.ConnectionString));

        // Keys live with the data (not the install folder) so secrets and antiforgery tokens survive updates.
        // On Windows the key files are themselves encrypted with DPAPI for the current user.
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("DevTools")
            .PersistKeysToFileSystem(new DirectoryInfo(options.KeysDirectory));
        if (OperatingSystem.IsWindows())
        {
            dataProtection.ProtectKeysWithDpapi();
        }

        services.TryAddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.TryAddSingleton<IToolStateStore, SqliteToolStateStore>();
        services.TryAddSingleton<ISecretStore, SqliteSecretStore>();
        services.TryAddSingleton<ITrackerStore, SqliteTrackerStore>();
        services.TryAddSingleton<IDiagramRepository, SqliteDiagramRepository>();

        // DEV NOTE: one instance registered under two types: the concrete class (the initializer needs its
        // synchronous BackUp) and the interface the UI uses. The lambda resolves the same singleton for both.
        services.TryAddSingleton<DatabaseMaintenance>();
        services.TryAddSingleton<IDatabaseMaintenance>(sp => sp.GetRequiredService<DatabaseMaintenance>());

        services.AddHostedService<DatabaseInitializer>();
        return services;
    }
}
