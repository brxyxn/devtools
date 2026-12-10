using DevTools.Core.Shell;

namespace DevTools.UI.Tools.JsonNormalizer;

/// <summary>The JSON Normalizer's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class JsonNormalizerTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string CasePascal = "case-pascal";
    public const string CaseCamel = "case-camel";
    public const string CaseSnake = "case-snake";
    public const string ToggleSort = "toggle-sort";
    public const string CopyOutput = "copy-output";
    public const string Download = "download";
    public const string Swap = "swap";
    public const string ResolveCollisions = "resolve-collision";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string ReadClipboard = "read-clipboard";
    public const string LoadSample = "load-sample";
    public const string Clear = "clear";

    // Alt+Shift, not Mod+Alt: Ctrl+Alt+M is a system-wide hotkey on some Windows PCs (the window never receives it)
    // and ⌘⌥M is macOS "Minimize all". Same letters as the Minifier's modes; shortcuts are per tool.
    public static readonly KeyChord PascalKeys = new("Alt+Shift+P");
    public static readonly KeyChord CamelKeys = new("Alt+Shift+M");
    public static readonly KeyChord SnakeKeys = new("Alt+Shift+S");
    public static readonly KeyChord CopyOutputKeys = new("Mod+Shift+C");
    public static readonly KeyChord DownloadKeys = new("Mod+S");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord ClearKeys = new("Mod+Shift+Backspace");

    public string Id => "json-normalizer";
    public string Title => "JSON Normalizer";
    public string Description => "Rename keys to PascalCase, camelCase or snake_case";
    public string Group => "JSON";
    public string Icon => "normalizer";
    public string Route => "/tools/json-normalizer";
    public int Order => 40;

    // Palette order follows the spec's "Command palette actions" list.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(CasePascal, "Target case: PascalCase", "normalizer", PascalKeys, InTextFields: true),
        new(CaseCamel, "Target case: camelCase", "normalizer", CamelKeys, InTextFields: true),
        new(CaseSnake, "Target case: snake_case", "normalizer", SnakeKeys, InTextFields: true),
        new(ToggleSort, "Toggle sort keys", "sort", null),
        new(CopyOutput, "Copy output", "copy", CopyOutputKeys, InTextFields: true),
        new(Download, "Download output", "download", DownloadKeys, InTextFields: true),
        new(Swap, "Use output as input", "swap", null, Undoable: true),
        new(ResolveCollisions, "Resolve key collisions…", "alert", null),
        new(OpenFile, "Open JSON file…", "file", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste JSON", "clipboard", null),
        new(ReadClipboard, "Read from clipboard", "clipboard", null),
        new(LoadSample, "Load sample JSON", "file", null),
        new(Clear, "Clear input", "trash", ClearKeys, InTextFields: true, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("JSON Normalizer", [
            new ShortcutRow("Target case: PascalCase", PascalKeys),
            new ShortcutRow("Target case: camelCase", CamelKeys),
            new ShortcutRow("Target case: snake_case", SnakeKeys),
            new ShortcutRow("Copy output", CopyOutputKeys),
            new ShortcutRow("Download output", DownloadKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Clear (with Undo)", ClearKeys),
        ]),
    ];
}
