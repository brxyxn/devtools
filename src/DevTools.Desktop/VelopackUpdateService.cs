using System.Diagnostics;
using DevTools.Core.Settings;
using DevTools.Core.Updates;
using Velopack;
using Velopack.Sources;

namespace DevTools.Desktop;

/// <summary>
/// Desktop updates with Velopack: finds a newer release on GitHub, downloads it in the background, and on "Restart
/// to update" quits, swaps the install and starts the new version. An update downloaded but not applied is
/// installed by Velopack the next time the app starts (<c>VelopackApp.Run</c> in Program.Main).
/// </summary>
/// <remarks>
/// Set <c>DEVTOOLS_UPDATE_FEED</c> to a folder made by <c>vpk pack</c> (or a URL) to test updates without GitHub.
/// </remarks>
public sealed class VelopackUpdateService(ISettingsStore settings, ISecretStore secrets, TimeProvider clock)
    : UpdateService(settings, secrets, clock)
{
    public const string FeedVariable = "DEVTOOLS_UPDATE_FEED";

    // The manager and release from the last check, used by DownloadAsync and RestartToUpdate. Only touched inside
    // CheckAsync (one at a time) and after it finished.
    private UpdateManager? _manager;
    private UpdateInfo? _found;

    public override bool CanRestartToUpdate => true;

    protected override bool DownloadsUpdates => true;

    protected override async Task<string?> FindNewerAsync(CancellationToken ct)
    {
        var manager = CreateManager();
        // `dotnet run` and the build folder are not installs: there is nothing for Velopack to replace.
        if (!manager.IsInstalled)
        {
            throw new UpdatesUnsupportedException("Updates work in the installed app. This copy runs from a build folder.");
        }

        var found = await manager.CheckForUpdatesAsync();
        _manager = manager;
        _found = found;
        return found?.TargetFullRelease.Version.ToString();
    }

    protected override Task DownloadAsync(Action<int> progress, CancellationToken ct) =>
        _manager is not null && _found is not null
            ? _manager.DownloadUpdatesAsync(_found, progress, cancelToken: ct)
            : Task.CompletedTask;

    public override void RestartToUpdate()
    {
        if (State.Status != UpdateStatus.Ready || _manager is null || _found is null)
        {
            return;
        }

        // Exits this process at once; Velopack's updater waits for it, swaps the files and starts the new version.
        _manager.ApplyUpdatesAndRestart(_found.TargetFullRelease);
    }

    // A link clicked inside the webview would replace the app's own page, so open it in the default browser.
    public override void OpenReleaseNotes()
    {
        if (State.ReleaseUrl is { } url && url.StartsWith(ReleaseFeed.RepositoryUrl + "/", StringComparison.Ordinal))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    // DEV NOTE: the GitHub source reads releases.<channel>.json from the newest GitHub Release (channel "win" or
    // "osx", chosen by vpk pack for the OS it ran on), so the Windows and macOS packages share one release.
    private static UpdateManager CreateManager() =>
        Environment.GetEnvironmentVariable(FeedVariable) is { Length: > 0 } feed
            ? new UpdateManager(feed)
            : new UpdateManager(new GithubSource(ReleaseFeed.RepositoryUrl, accessToken: null, prerelease: false));
}
