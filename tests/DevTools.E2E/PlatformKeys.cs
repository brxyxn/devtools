namespace DevTools.E2E;

/// <summary>
/// Keys and labels that differ between macOS and Windows/Linux. The browser runs on the same machine as the tests, so
/// the test process's OS is the browser's OS: the app shows Mac labels and Monaco uses its Mac bindings on a Mac.
/// </summary>
// DEV NOTE: a static class is a bag of functions with no instance, like a Go package's top-level funcs or a TypeScript
// module of exported consts. The `=>` properties are computed on every read, like a getter (`get docEnd() { ... }`).
// OperatingSystem.IsMacOS() is .NET's runtime.GOOS == "darwin" / process.platform === "darwin".
//
// Why not pin a Windows user agent for every page instead (one place, same keys everywhere)? Only the page would
// believe it: Playwright resolves ControlOrMeta to ⌘ from the host OS, and on macOS it adds Chromium's native Mac
// editing commands to keys such as Home/End. A Windows-labelled page driven with Mac keys matches no real user, and
// the Mac paths (labels, Monaco's Mac keymap) are part of what the app ships, so the tests follow the host instead.
internal static class PlatformKeys
{
    private static bool Mac => OperatingSystem.IsMacOS();

    /// <summary>Caret to the start of a Monaco document: Ctrl+Home, or ⌘↑ on macOS (Monaco has no ⌘Home there).</summary>
    public static string DocumentStart => Mac ? "Meta+ArrowUp" : "Control+Home";

    /// <summary>Caret to the end of a Monaco document: Ctrl+End, or ⌘↓ on macOS (Monaco has no ⌘End there).</summary>
    public static string DocumentEnd => Mac ? "Meta+ArrowDown" : "Control+End";

    /// <summary>How the shell writes a chord in a tooltip: <c>Alt+N</c>, or <c>⌥N</c> on macOS (KeyChord.ToDisplayString).</summary>
    public static string Label(string windows, string mac) => Mac ? mac : windows;
}
