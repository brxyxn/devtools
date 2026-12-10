namespace DevTools.Core.Shell;

/// <summary>
/// The desktop window's keyboard (v1.14.0). The window is a WebView, so the browser's own shortcuts (print, find,
/// reload, back) would still run; <c>shell.js</c> cancels them there, and <c>Ctrl+N</c> / <c>⌘N</c> becomes "New".
/// In a browser tab none of this applies: the browser keeps its shortcuts and New stays <c>Alt+N</c>.
/// </summary>
public static class DesktopKeyboard
{
    /// <summary>"New" in the desktop window: Mermaid's New diagram and the Daily Tracker's New task.</summary>
    public static KeyChord New { get; } = new("Mod+N");

    /// <summary>Shortcuts dialog, Desktop window column: one row for both tools.</summary>
    public static ShortcutRow NewRow { get; } = new("New diagram / task", New);

    /// <summary>
    /// The muted note under that row, with the keys for <paramref name="platform"/>:
    /// "Browser shortcuts are off here: Ctrl+P, Ctrl+F outside an editor, F5, …".
    /// </summary>
    public static string Note(KeyPlatform platform)
    {
        string K(string combo) => new KeyChord(combo).ToDisplayString(platform);
        return $"Browser shortcuts are off here: {K("Mod+P")}, {K("Mod+F")} outside an editor, F5, {K("Mod+R")}, " +
               $"{K("Alt+ArrowLeft")} / {K("ArrowRight")} and {K("Mod+W")} do nothing. In a browser tab, New stays {K("Alt+N")}.";
    }

    /// <summary>
    /// Whether the desktop keyboard is on: always in the desktop app; in a Development web host also when the
    /// request carries the <see cref="TestCookie"/> (Playwright and the visual check use it).
    /// </summary>
    public static bool IsOn(AppChannel channel, bool development, string? testCookie) =>
        channel == AppChannel.Desktop || (development && testCookie == "1");

    /// <summary>Cookie that turns the desktop keyboard on in a Development web host, for tests: <c>devtools-desktop-keyboard=1</c>.</summary>
    public const string TestCookie = "devtools-desktop-keyboard";
}
