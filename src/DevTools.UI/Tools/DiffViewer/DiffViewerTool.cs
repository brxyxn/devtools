using DevTools.Core.Shell;

namespace DevTools.UI.Tools.DiffViewer;

/// <summary>The Diff Viewer's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class DiffViewerTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string NextChange = "next-change";
    public const string PreviousChange = "previous-change";
    public const string ApplyRight = "apply-right";
    public const string ApplyLeft = "apply-left";
    public const string Swap = "swap";
    public const string ToggleJson = "toggle-json";
    public const string ToggleWhitespace = "toggle-whitespace";
    public const string ToggleCollapse = "toggle-collapse";
    public const string ToggleInline = "toggle-inline";
    public const string CopyPatch = "copy-patch";
    public const string OpenLeft = "open-left";
    public const string OpenRight = "open-right";
    public const string SwitchSide = "switch-side";
    public const string LoadSample = "load-sample";
    public const string Clear = "clear";

    public static readonly KeyChord NextChangeKeys = new("F7");
    public static readonly KeyChord PreviousChangeKeys = new("Shift+F7");
    public static readonly KeyChord ApplyRightKeys = new("Mod+Shift+ArrowRight");
    public static readonly KeyChord ApplyLeftKeys = new("Mod+Shift+ArrowLeft");
    public static readonly KeyChord ToggleJsonKeys = new("Mod+Shift+J");
    public static readonly KeyChord ToggleWhitespaceKeys = new("Mod+Shift+I");
    public static readonly KeyChord CopyPatchKeys = new("Mod+Shift+C");
    public static readonly KeyChord OpenLeftKeys = new("Mod+O");
    public static readonly KeyChord OpenRightKeys = new("Mod+Shift+O");

    // "Ctrl" stays the Control key on macOS (⌃Tab), as the spec's table says; ⌘Tab belongs to the OS app switcher.
    public static readonly KeyChord SwitchSideKeys = new("Ctrl+Tab");

    public string Id => "diff";
    public string Title => "Diff Viewer";
    public string Description => "Compare two texts or files, GoLand keys, JSON-aware";
    public string Group => "Text";
    public string Icon => "diff";
    public string Route => "/tools/diff";

    // After the Regex Checker (70), as in the mockup's sidebar.
    public int Order => 80;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list. The focus is nearly always inside a
    // Monaco editor (a text field to the shell), so every key that is not already safe there is InTextFields:
    // Mod+Shift+←/→ would otherwise stay "select word", Mod+Shift+C stays "copy" in plain inputs only.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(NextChange, "Next change", "arrow-down", NextChangeKeys, InTextFields: true),
        new(PreviousChange, "Previous change", "arrow-up", PreviousChangeKeys, InTextFields: true),
        new(ApplyRight, "Apply change to the right side", "arrow-right", ApplyRightKeys, InTextFields: true),
        new(ApplyLeft, "Apply change to the left side", "chevron-left", ApplyLeftKeys, InTextFields: true),
        new(Swap, "Swap sides", "swap", null, Undoable: true),
        new(ToggleJson, "Toggle JSON-aware mode", "braces", ToggleJsonKeys, InTextFields: true),
        new(ToggleWhitespace, "Toggle ignore whitespace", "filter", ToggleWhitespaceKeys, InTextFields: true),
        new(ToggleCollapse, "Collapse / expand unchanged regions", "fold", null),
        new(ToggleInline, "Toggle side-by-side / inline", "columns", null),
        new(CopyPatch, "Copy as unified patch", "copy", CopyPatchKeys, InTextFields: true),
        new(OpenLeft, "Open file on the left", "folder", OpenLeftKeys, InTextFields: true),
        new(OpenRight, "Open file on the right", "folder", OpenRightKeys, InTextFields: true),
        new(Clear, "Clear both sides (Undo)", "trash", null, Undoable: true),
        new(SwitchSide, "Switch focus between sides", "swap", SwitchSideKeys, InTextFields: true),
        new(LoadSample, "Load sample comparison", "sparkles", null),
    ];

    /// <summary>The diff keys, as the F1 help and the page's keymap panel list them.</summary>
    public static ShortcutGroup DiffKeys { get; } = new("Diff Viewer",
    [
        new ShortcutRow("Next / previous change", new KeyChord("F7 / Shift+F7")),
        new ShortcutRow("Apply change → right", ApplyRightKeys),
        new ShortcutRow("Apply change ← left", ApplyLeftKeys),
        new ShortcutRow("JSON-aware mode", ToggleJsonKeys),
        new ShortcutRow("Ignore whitespace", ToggleWhitespaceKeys),
        new ShortcutRow("Copy as patch", CopyPatchKeys),
        new ShortcutRow("Open file left / right", new KeyChord("Mod+O / Mod+Shift+O")),
        new ShortcutRow("Switch focus between sides", SwitchSideKeys),
    ]);

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } = [DiffKeys];
}
