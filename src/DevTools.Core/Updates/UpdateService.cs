using DevTools.Core.Settings;

namespace DevTools.Core.Updates;

/// <summary>Where releases are published. One GitHub repository feeds the desktop updater, the Docker image and the release notes.</summary>
public static class ReleaseFeed
{
    public const string RepositoryUrl = "https://github.com/brxyxn/devtools";

    /// <summary>The Docker image; release.yml pushes <c>:X.Y.Z</c> and <c>:latest</c>.</summary>
    public const string Image = "ghcr.io/brxyxn/devtools";

    /// <summary>The GitHub Release page of <paramref name="version"/> ("0.1.1" → …/releases/tag/v0.1.1).</summary>
    public static string ReleaseUrl(string version) => $"{RepositoryUrl}/releases/tag/v{version}";
}

/// <summary>The app's updater as the UI sees it: one per process, shared by every window and tab.</summary>
public interface IUpdateService
{
    UpdateState State { get; }

    /// <summary>Raised on any thread whenever <see cref="State"/> changes.</summary>
    event Action? Changed;

    /// <summary>The desktop app installs updates itself ("Restart to update"); web and Docker only report them.</summary>
    bool CanRestartToUpdate { get; }

    /// <summary>Reads the last check time saved by an earlier run. Cheap to call again.</summary>
    Task LoadAsync(CancellationToken ct = default);

    /// <summary>Asks GitHub for a newer release and, on the desktop, downloads it. Does nothing when a check is already running.</summary>
    Task CheckAsync(CancellationToken ct = default);

    /// <summary>Desktop only: quits, applies the downloaded update and starts the new version.</summary>
    void RestartToUpdate();

    /// <summary>"Later": hides the banner until the next launch.</summary>
    void DismissBanner();

    /// <summary>Opens the new release's notes in the system browser. Only the desktop window needs this (a browser tab follows a link).</summary>
    void OpenReleaseNotes();
}

/// <summary>Thrown by <see cref="UpdateService.FindNewerAsync"/> when this copy of the app cannot update at all.</summary>
public sealed class UpdatesUnsupportedException(string message) : Exception(message);

/// <summary>
/// The update flow shared by every channel — check, download (desktop), remember the last check, report state —
/// with the channel-specific parts left to subclasses: Velopack in DevTools.Desktop, the GitHub Releases API for
/// web and Docker in DevTools.Web.
/// </summary>
// DEV NOTE: an abstract base class with `protected abstract` hooks is the template-method pattern. Go would pass
// an interface with FindNewer/Download into a struct that holds the shared logic; C# lets the subclass fill the
// gaps directly. The primary constructor parameters (settings, secrets, clock) are captured as private fields.
public abstract class UpdateService(ISettingsStore settings, ISecretStore secrets, TimeProvider clock) : IUpdateService
{
    // DEV NOTE: SemaphoreSlim(1, 1) is an async-friendly mutex (Go: a sync.Mutex you can wait on with `await`).
    // WaitAsync(0) is TryLock: it returns false at once when another check holds it.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // DEV NOTE: `volatile` makes every thread see the latest reference. State is replaced as a whole (records are
    // immutable), so readers never see a half-updated object — no lock needed for reads.
    private volatile UpdateState _state = UpdateState.Initial;
    private bool _loaded;

    public UpdateState State => _state;

    public event Action? Changed;

    public abstract bool CanRestartToUpdate { get; }

    /// <summary>Desktop: true, so a found release is downloaded and becomes Ready. Web/Docker: false, it becomes Available.</summary>
    protected virtual bool DownloadsUpdates => false;

    /// <summary>The newer release's version, or null when the running version is the newest.</summary>
    /// <param name="ct">Cancels the check.</param>
    /// <exception cref="UpdatesUnsupportedException">This copy cannot update (not installed, …).</exception>
    protected abstract Task<string?> FindNewerAsync(CancellationToken ct);

    /// <summary>Downloads the release found by the last <see cref="FindNewerAsync"/>. Reports 0–100.</summary>
    protected virtual Task DownloadAsync(Action<int> progress, CancellationToken ct) => Task.CompletedTask;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        // Versions before the repository went public kept a GitHub token for the update check. It is not used any
        // more; don't leave a credential behind on the device.
        await secrets.DeleteAsync(SecretKeys.LegacyGitHubToken, ct);
        var lastChecked = await settings.GetAsync<DateTime?>(SettingKeys.UpdatesLastCheckedUtc, null, ct);
        if (lastChecked is not null && _state.LastCheckedUtc is null)
        {
            Set(_state with { LastCheckedUtc = lastChecked });
        }
    }

    public async Task CheckAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            await LoadAsync(ct);
            if (_state.Status == UpdateStatus.Ready)
            {
                return; // already downloaded; nothing newer to fetch until the restart
            }

            Set(_state with { Status = UpdateStatus.Checking, Message = null, Progress = 0 });
            var version = await FindNewerAsync(ct);
            var checkedUtc = clock.GetUtcNow().UtcDateTime;
            await settings.SetAsync<DateTime?>(SettingKeys.UpdatesLastCheckedUtc, checkedUtc, ct);

            if (version is null)
            {
                Set(_state with { Status = UpdateStatus.UpToDate, NewVersion = null, ReleaseUrl = null, LastCheckedUtc = checkedUtc });
                return;
            }

            var found = _state with { NewVersion = version, ReleaseUrl = ReleaseFeed.ReleaseUrl(version), LastCheckedUtc = checkedUtc };
            if (!DownloadsUpdates)
            {
                Set(found with { Status = UpdateStatus.Available });
                return;
            }

            Set(found with { Status = UpdateStatus.Downloading });
            await DownloadAsync(p => Set(_state with { Progress = Math.Clamp(p, 0, 100) }), ct);
            Set(_state with { Status = UpdateStatus.Ready, Progress = 100 });
        }
        catch (UpdatesUnsupportedException ex)
        {
            Set(_state with { Status = UpdateStatus.Unsupported, Message = ex.Message });
        }
        // DEV NOTE: a failed check is normal (offline, rate limit, no release yet). It must end up as
        // a message in Settings, never as an exception that takes down the caller — the launch check runs in the
        // background with nobody to catch it. Cancellation is the one exception that should keep propagating.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Set(_state with { Status = UpdateStatus.Failed, Message = ex.Message });
        }
        finally
        {
            _gate.Release();
        }
    }

    public virtual void RestartToUpdate() =>
        throw new NotSupportedException("Only the installed desktop app can install updates.");

    public void DismissBanner() => Set(_state with { BannerDismissed = true });

    public virtual void OpenReleaseNotes()
    {
    }

    protected void Set(UpdateState state)
    {
        _state = state;
        Changed?.Invoke();
    }
}
