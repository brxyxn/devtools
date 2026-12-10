namespace DevTools.Core.Settings;

/// <summary>
/// App-wide settings as JSON values by key. In v0.1.0's shell milestone it is held in memory; the data
/// milestone backs it with the SQLite <c>Setting</c> table without changing callers.
/// </summary>
// DEV NOTE: Task<T> is C#'s promise/future (TS `Promise<T>`); `async`/`await` work like in TS. The
// CancellationToken parameter is the equivalent of Go's ctx for cancellation; `= default` makes it optional.
public interface ISettingsStore
{
    /// <summary>The stored value, or <paramref name="fallback"/> when the key is missing or not readable as <typeparamref name="T"/>.</summary>
    Task<T> GetAsync<T>(string key, T fallback, CancellationToken ct = default);

    /// <summary>Stores <paramref name="value"/> (serialized as JSON), replacing any previous value.</summary>
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);
}

/// <summary>Setting keys, in one place so typos fail at compile time.</summary>
public static class SettingKeys
{
    public const string Theme = "appearance.theme";
    public const string EditorFontSize = "appearance.editorFontSize";
    public const string SidebarCollapsed = "shell.sidebarCollapsed";
    public const string WelcomeDismissed = "shell.welcomeDismissed";
    public const string UpdatesCheckAtLaunch = "updates.checkAtLaunch";
    public const string UpdatesLastCheckedUtc = "updates.lastCheckedUtc";
}

/// <summary>The user's theme choice. <see cref="System"/> follows the OS and changes with it.</summary>
public enum ThemePreference
{
    Dark,
    Light,
    System,
}
