using DevTools.Core.Shell;

namespace DevTools.UI.Tools.Mermaid;

/// <summary>The Mermaid Editor's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class MermaidTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string Save = "mm-save";
    public const string Export = "mm-export";
    public const string Fit = "mm-fit";
    public const string ZoomIn = "mm-zoom-in";
    public const string ZoomOut = "mm-zoom-out";
    public const string Zoom100 = "mm-zoom-100";
    public const string New = "mm-new";
    public const string Templates = "mm-templates";
    public const string Drawer = "mm-diagrams";
    public const string Open = "mm-open";
    public const string Paste = "mm-paste";
    public const string ExportSvg = "mm-export-svg";
    public const string ExportPng1 = "mm-export-png";
    public const string ExportPng2 = "mm-export-png2";
    public const string ExportPdf = "mm-export-pdf";
    public const string CopyImage = "mm-copy-image";
    public const string CopySvg = "mm-copy-svg";
    public const string CopySource = "mm-copy-source";
    public const string ToggleView = "mm-toggle-view";
    public const string Theme = "mm-theme";
    public const string Delete = "mm-delete";

    public static readonly KeyChord SaveKeys = new("Mod+S");
    public static readonly KeyChord ExportKeys = new("Mod+E");
    public static readonly KeyChord FitKeys = new("Mod+0");
    public static readonly KeyChord ZoomInKeys = new("=");
    public static readonly KeyChord ZoomOutKeys = new("-");
    public static readonly KeyChord Zoom100Keys = new("Shift+0");
    public static readonly KeyChord NewKeys = new("Alt+N");
    public static readonly KeyChord TemplatesKeys = new("Alt+T");
    public static readonly KeyChord DrawerKeys = new("Alt+D");
    public static readonly KeyChord OpenKeys = new("Mod+O");
    public static readonly KeyChord PasteKeys = new("Mod+Shift+V");
    public static readonly KeyChord CopyImageKeys = new("Mod+Shift+C");
    public static readonly KeyChord ToggleViewKeys = new("Mod+Shift+P");

    public string Id => "mermaid";
    public string Title => "Mermaid Editor";
    public string Description => "Live preview, pan/zoom, export";
    public string Group => "Diagrams";
    public string Icon => "mermaid";
    public string Route => "/tools/mermaid";

    // After the Diff Viewer (80): the tenth tool, so Alt+0 jumps here, as in the mockup.
    public int Order => 90;

    // DEV NOTE: palette order follows the spec's list. The caret is usually in the Monaco editor (a text field to the
    // shell), so modified keys that Monaco would otherwise handle are InTextFields. "=", "-" and Shift+0 have no
    // modifier: they type in the editor and only zoom when the focus is elsewhere (InTextFields stays false).
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(Save, "Save diagram", "save", SaveKeys, InTextFields: true),
        new(Export, "Export…", "download", ExportKeys, InTextFields: true),
        new(Fit, "Zoom to fit", "fit", FitKeys, InTextFields: true),
        new(ZoomIn, "Zoom in", "zoom-in", ZoomInKeys),
        new(ZoomOut, "Zoom out", "zoom-out", ZoomOutKeys),
        new(Zoom100, "Zoom to 100%", "search", Zoom100Keys),
        // v1.14.0: Ctrl+N / ⌘N too in the desktop window (shown there instead of Alt+N, which keeps working).
        new(New, "New diagram", "plus", NewKeys, Undoable: true, DesktopKeys: DesktopKeyboard.New),
        new(Templates, "Insert template or snippet…", "layers", TemplatesKeys),
        new(Drawer, "Toggle saved diagrams", "sidebar", DrawerKeys),
        new(Open, "Open .mmd file…", "upload", OpenKeys, InTextFields: true),
        new(Paste, "Paste source from clipboard", "clipboard", PasteKeys, InTextFields: true, Undoable: true),
        new(ExportSvg, "Export as SVG", "download", null),
        new(ExportPng1, "Export as PNG (1x)", "image", null),
        new(ExportPng2, "Export as PNG (2x)", "image", null),
        new(ExportPdf, "Export as PDF", "file", null),
        new(CopyImage, "Copy image (PNG)", "copy", CopyImageKeys, InTextFields: true),
        new(CopySvg, "Copy SVG markup", "copy", null),
        new(CopySource, "Copy Mermaid source", "copy", null),
        new(ToggleView, "Switch Source / Preview (narrow)", "columns", ToggleViewKeys, InTextFields: true),
        new(Theme, "Diagram theme…", "sun", null),
        new(Delete, "Delete diagram", "trash", null, Undoable: true),
    ];

    /// <summary>Keys handled by the canvas and divider themselves, listed in the F1 help.</summary>
    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("Mermaid preview",
        [
            new ShortcutRow("Zoom at cursor", new KeyChord("Mod+Wheel")),
            new ShortcutRow("Pan (canvas focused)", new KeyChord("ArrowLeft / ArrowRight / ArrowUp / ArrowDown")),
            new ShortcutRow("Resize split (divider focused)", new KeyChord("ArrowLeft / ArrowRight")),
        ]),
    ];
}
