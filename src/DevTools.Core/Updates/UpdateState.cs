namespace DevTools.Core.Updates;

/// <summary>Where the update check is. The UI's text and buttons follow from it.</summary>
public enum UpdateStatus
{
    /// <summary>Not checked since the app started.</summary>
    Idle,

    Checking,

    /// <summary>The newest release is the running version.</summary>
    UpToDate,

    /// <summary>Desktop: downloading the new release in the background.</summary>
    Downloading,

    /// <summary>Desktop: downloaded; "Restart to update" applies it.</summary>
    Ready,

    /// <summary>Web and Docker: a newer release exists; the user updates by pulling the image or the source.</summary>
    Available,

    /// <summary>Updates cannot work in this copy, for example the desktop app run from a build folder instead of installed.</summary>
    Unsupported,

    Failed,
}

/// <summary>A snapshot of the updater, shown in Settings → Updates and in the update banner.</summary>
/// <param name="Status">Where the check is.</param>
/// <param name="NewVersion">The release found ("0.1.1"), when there is one.</param>
/// <param name="ReleaseUrl">Its GitHub Release page ("What's new").</param>
/// <param name="Progress">Download progress, 0–100, while <see cref="UpdateStatus.Downloading"/>.</param>
/// <param name="Message">Why it failed or is unsupported; null otherwise.</param>
/// <param name="LastCheckedUtc">When a check last finished (any result but Failed), across restarts.</param>
/// <param name="BannerDismissed">"Later" was clicked: hide the banner until the next launch.</param>
// DEV NOTE: a positional record is an immutable value type with value equality (TS: a readonly object type;
// Go: a struct compared with ==). `state with { Status = ... }` makes a changed copy, like `{ ...state, status }`.
public sealed record UpdateState(
    UpdateStatus Status,
    string? NewVersion = null,
    string? ReleaseUrl = null,
    int Progress = 0,
    string? Message = null,
    DateTime? LastCheckedUtc = null,
    bool BannerDismissed = false)
{
    public static UpdateState Initial { get; } = new(UpdateStatus.Idle);

    /// <summary>Show the banner: a release is ready (desktop) or available (web, Docker) and "Later" was not clicked.</summary>
    public bool ShowBanner => (Status is UpdateStatus.Ready or UpdateStatus.Available) && !BannerDismissed;
}
