using DevTools.Core.Shell;

namespace DevTools.UI.Tools.JsonViewer;

/// <summary>The JSON Viewer's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class JsonViewerTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string Search = "search";
    public const string NextMatch = "next-match";
    public const string PreviousMatch = "previous-match";
    public const string CopyValue = "copy-value";
    public const string CopyPath = "copy-path";
    public const string ExpandAll = "expand-all";
    public const string CollapseAll = "collapse-all";
    public const string ToggleView = "toggle-view";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string ReadClipboard = "read-clipboard";
    public const string LoadSample = "load-sample";
    public const string Clear = "clear";

    public static readonly KeyChord SearchKeys = new("Mod+F");
    public static readonly KeyChord NextMatchKeys = new("F3");
    public static readonly KeyChord PreviousMatchKeys = new("Shift+F3");
    public static readonly KeyChord CopyValueKeys = new("Mod+Shift+C");
    public static readonly KeyChord CopyPathKeys = new("Mod+Alt+C");
    public static readonly KeyChord ExpandAllKeys = new("Mod+Shift+]");
    public static readonly KeyChord CollapseAllKeys = new("Mod+Shift+[");
    public static readonly KeyChord ToggleViewKeys = new("Mod+Shift+R");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord ClearKeys = new("Mod+Shift+Backspace");

    /// <summary>Tree-only actions whose keys belong to the Raw editor (Find, F3, fold) while it is shown.</summary>
    public static readonly IReadOnlySet<string> TreeOnlyKeys = new HashSet<string>([Search, NextMatch, PreviousMatch, ExpandAll, CollapseAll]);

    public string Id => "json-viewer";
    public string Title => "JSON Viewer";
    public string Description => "Tree with real keys, fold, search, copy path";
    public string Group => "JSON";
    public string Icon => "viewer";
    public string Route => "/tools/json-viewer";

    // Right after the Validator, as in the mockup's sidebar.
    public int Order => 25;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list. Copy value is not InTextFields:
    // Mod+Shift+C stays the text field's own while typing in the search box.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(Search, "Search keys and values", "search", SearchKeys, InTextFields: true),
        new(NextMatch, "Next match", "arrow-down", NextMatchKeys, InTextFields: true),
        new(PreviousMatch, "Previous match", "arrow-up", PreviousMatchKeys, InTextFields: true),
        new(CopyValue, "Copy value of selected node", "copy", CopyValueKeys),
        new(CopyPath, "Copy path of selected node", "link", CopyPathKeys, InTextFields: true),
        new(ExpandAll, "Expand all", "chevron-down", ExpandAllKeys, InTextFields: true),
        new(CollapseAll, "Collapse all", "chevron-up", CollapseAllKeys, InTextFields: true),
        new(ToggleView, "Switch Tree / Raw view", "swap", ToggleViewKeys, InTextFields: true),
        new(OpenFile, "Open JSON file…", "file", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste JSON", "clipboard", null),
        new(ReadClipboard, "Read from clipboard", "clipboard", null),
        new(LoadSample, "Load sample JSON", "sparkles", null),
        new(Clear, "Clear document", "trash", ClearKeys, InTextFields: true, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("JSON Viewer", [
            new ShortcutRow("Search keys and values", SearchKeys),
            new ShortcutRow("Next / previous match", new KeyChord("F3 / Shift+F3")),
            new ShortcutRow("Copy value of selected node", CopyValueKeys),
            new ShortcutRow("Copy path of selected node", CopyPathKeys),
            new ShortcutRow("Expand / collapse node", new KeyChord("ArrowRight / ArrowLeft")),
            new ShortcutRow("Expand all / collapse all", new KeyChord("Mod+Shift+] / Mod+Shift+[")),
            new ShortcutRow("Switch Tree / Raw view", ToggleViewKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Clear (with Undo)", ClearKeys),
        ]),
    ];
}
