namespace DevTools.Data;

/// <summary>
/// Where DevTools keeps its data. Never inside the install folder: the updater replaces that folder.
/// </summary>
/// <remarks>
/// Order: <c>DEVTOOLS_DATA_DIR</c> → <c>/data</c> in a container → the per-OS application data folder
/// (<c>%LOCALAPPDATA%\DevTools</c>, <c>~/Library/Application Support/DevTools</c>, <c>~/.local/share/DevTools</c>).
/// </remarks>
public static class DataPaths
{
    public const string DataDirVariable = "DEVTOOLS_DATA_DIR";
    public const string DatabaseFileName = "devtools.db";

    /// <summary>Resolves (does not create) the data directory.</summary>
    // DEV NOTE: Func<string, string?> is a function value, like Go's `func(string) string`. Taking the
    // environment lookup as a parameter (default: the real one) lets tests pass a fake without touching
    // process-wide state — the same trick as passing `os.Getenv` into a Go function.
    public static string ResolveDataDirectory(Func<string, string?>? getEnv = null, bool? runningInContainer = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;

        if (getEnv(DataDirVariable) is { Length: > 0 } custom)
            return Path.GetFullPath(custom);

        // The official .NET container images set this variable.
        if (runningInContainer ?? getEnv("DOTNET_RUNNING_IN_CONTAINER") == "true")
            return "/data";

        // DEV NOTE: SpecialFolder.LocalApplicationData maps to %LOCALAPPDATA% on Windows,
        // ~/Library/Application Support on macOS (since .NET 8) and ~/.local/share on Linux.
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return Path.Combine(root, "DevTools");
    }

    public static string DatabasePath(string dataDirectory) => Path.Combine(dataDirectory, DatabaseFileName);
}
