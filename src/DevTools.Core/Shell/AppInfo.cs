namespace DevTools.Core.Shell;

/// <summary>How this copy of the app is running; decides what Settings → Updates offers.</summary>
public enum AppChannel
{
    /// <summary><c>dotnet run --project src/DevTools.Web</c> or any non-container web host.</summary>
    Web,

    /// <summary>The web host inside a container: updates mean pulling a new image.</summary>
    Docker,

    /// <summary>The installed desktop app: updates come through Velopack.</summary>
    Desktop,
}

/// <summary>Facts about the running app, shown in Settings. Registered once by the host.</summary>
/// <param name="Version">Product version without build metadata: "0.1.0".</param>
/// <param name="Channel">Desktop, Docker or plain web.</param>
/// <param name="Platform">OS and architecture: "Windows x64".</param>
/// <param name="DatabasePath">Full path of the SQLite file.</param>
public sealed record AppInfo(string Version, AppChannel Channel, string Platform, string DatabasePath);
