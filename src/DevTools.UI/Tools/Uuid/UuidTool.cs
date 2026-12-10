using DevTools.Core.Shell;

namespace DevTools.UI.Tools.Uuid;

/// <summary>The UUID Generator's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class UuidTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string Generate = "generate";
    public const string CopyAll = "copy-all";
    public const string CopyFirst = "copy-first";
    public const string UseV4 = "use-v4";
    public const string UseV7 = "use-v7";
    public const string ToggleUpper = "toggle-upper";
    public const string ToggleHyphens = "toggle-hyphens";
    public const string Download = "download";
    public const string DecodeClipboard = "decode-clipboard";
    public const string Clear = "clear";

    public static readonly KeyChord GenerateKeys = new("Mod+Enter");
    public static readonly KeyChord CopyAllKeys = new("Mod+Shift+C");

    // DEV NOTE: with Shift held, e.key is "!" on most layouts, so shell.js matches digits by their physical key
    // (e.code "Digit1"); the chord is written with the digit.
    public static readonly KeyChord CopyFirstKeys = new("Mod+Shift+1");
    public static readonly KeyChord DownloadKeys = new("Mod+S");
    public static readonly KeyChord DecodeClipboardKeys = new("Mod+Shift+V");

    public string Id => "uuid";
    public string Title => "UUID Generator";
    public string Description => "v4 and v7, bulk, formats, decode timestamps";
    public string Group => "Encode & generate";
    public string Icon => "uuid";
    public string Route => "/tools/uuid";
    public int Order => 60;

    // Palette order follows the spec's "Command palette actions" list. Every shortcut is InTextFields, so it works
    // while the caret is in the Count or Decode field: Mod+S downloads instead of the browser's "Save page".
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(Generate, "Generate UUIDs", "refresh", GenerateKeys, InTextFields: true),
        new(CopyAll, "Copy all UUIDs", "copy", CopyAllKeys, InTextFields: true),
        new(CopyFirst, "Copy first UUID", "copy", CopyFirstKeys, InTextFields: true),
        new(UseV4, "Use version 4 (random)", "hash", null),
        new(UseV7, "Use version 7 (time-ordered)", "clock", null),
        new(ToggleUpper, "Toggle UPPERCASE", "type", null),
        new(ToggleHyphens, "Toggle hyphens", "minifier", null),
        new(Download, "Download list as .txt", "download", DownloadKeys, InTextFields: true),
        new(DecodeClipboard, "Decode UUID from clipboard", "clipboard", DecodeClipboardKeys, InTextFields: true),
        new(Clear, "Clear generated list", "trash", null, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("UUID Generator", [
            new ShortcutRow("Generate", GenerateKeys),
            new ShortcutRow("Copy all", CopyAllKeys),
            new ShortcutRow("Copy first", CopyFirstKeys),
            new ShortcutRow("Download .txt", DownloadKeys),
            new ShortcutRow("Decode from clipboard", DecodeClipboardKeys),
        ]),
    ];
}
