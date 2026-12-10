using DevTools.Core.Shell;

namespace DevTools.UI.Tools.JsonMinifier;

/// <summary>The JSON Minifier's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class JsonMinifierTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string ModeMinify = "mode-minify";
    public const string ModePretty = "mode-pretty";
    public const string IndentTwo = "indent-2";
    public const string IndentFour = "indent-4";
    public const string IndentTab = "indent-tab";
    public const string ToggleSort = "toggle-sort";
    public const string CopyOutput = "copy-output";
    public const string Download = "download";
    public const string StripJsonc = "strip-jsonc";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string ReadClipboard = "read-clipboard";
    public const string LoadSample = "load-sample";
    public const string Clear = "clear";

    public static readonly KeyChord MinifyKeys = new("Alt+Shift+M");
    public static readonly KeyChord PrettyKeys = new("Alt+Shift+P");
    public static readonly KeyChord CopyOutputKeys = new("Mod+Shift+C");
    public static readonly KeyChord DownloadKeys = new("Mod+S");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord ClearKeys = new("Mod+Shift+Backspace");

    public string Id => "json-minifier";
    public string Title => "JSON Minifier";
    public string Description => "Minify or pretty-print, with the size before and after";
    public string Group => "JSON";
    public string Icon => "minifier";
    public string Route => "/tools/json-minifier";
    public int Order => 30;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list. Shortcuts fire in the editors too
    // (InTextFields), so Mod+S downloads instead of the browser's "Save page" while typing.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(ModeMinify, "Mode: Minify", "minifier", MinifyKeys, InTextFields: true),
        new(ModePretty, "Mode: Pretty-print", "braces", PrettyKeys, InTextFields: true),
        new(IndentTwo, "Indent with 2 spaces", "braces", null),
        new(IndentFour, "Indent with 4 spaces", "braces", null),
        new(IndentTab, "Indent with tabs", "braces", null),
        new(ToggleSort, "Toggle sort keys", "sort", null),
        new(CopyOutput, "Copy output", "copy", CopyOutputKeys, InTextFields: true),
        new(Download, "Download output", "download", DownloadKeys, InTextFields: true),
        new(StripJsonc, "Strip comments and trailing commas (JSONC)", "sparkles", null),
        new(OpenFile, "Open JSON file…", "file", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste JSON", "clipboard", null),
        new(ReadClipboard, "Read from clipboard", "clipboard", null),
        new(LoadSample, "Load sample JSON", "file", null),
        new(Clear, "Clear input", "trash", ClearKeys, InTextFields: true, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("JSON Minifier", [
            new ShortcutRow("Mode: Minify", MinifyKeys),
            new ShortcutRow("Mode: Pretty-print", PrettyKeys),
            new ShortcutRow("Copy output", CopyOutputKeys),
            new ShortcutRow("Download output", DownloadKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Clear (with Undo)", ClearKeys),
        ]),
    ];
}
