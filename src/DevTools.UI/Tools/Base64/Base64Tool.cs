using DevTools.Core.Shell;

namespace DevTools.UI.Tools.Base64;

/// <summary>The Base64 tool's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class Base64Tool : IToolModule
{
    // Action ids: the page matches on these.
    public const string Run = "run";
    public const string SwitchMode = "switch-mode";
    public const string UseOutput = "use-output";
    public const string ToggleUrl = "toggle-url";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string CopyOutput = "copy-output";
    public const string Download = "download";
    public const string CopyDataUri = "copy-data-uri";
    public const string Clear = "clear";

    public static readonly KeyChord RunKeys = new("Mod+Enter");
    public static readonly KeyChord SwitchModeKeys = new("Mod+Shift+E");
    public static readonly KeyChord UseOutputKeys = new("Mod+Shift+S");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord PasteKeys = new("Mod+Shift+V");
    public static readonly KeyChord CopyOutputKeys = new("Mod+Shift+C");
    public static readonly KeyChord DownloadKeys = new("Mod+S");

    public string Id => "base64";
    public string Title => "Base64";
    public string Description => "Encode and decode text, files, images and PDFs";
    public string Group => "Encode & generate";
    public string Icon => "base64";
    public string Route => "/tools/base64";
    public int Order => 50;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list. Every shortcut is InTextFields, so
    // it fires while the caret is in an editor: Mod+Enter converts instead of Monaco's "insert line below", and Mod+S
    // downloads instead of the browser's "Save page".
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(Run, "Encode / decode now", "play", RunKeys, InTextFields: true),
        new(SwitchMode, "Switch encode ↔ decode", "swap", SwitchModeKeys, InTextFields: true),
        new(UseOutput, "Use output as input", "refresh", UseOutputKeys, InTextFields: true),
        new(ToggleUrl, "Toggle base64url alphabet (- _ no padding)", "link", null),
        new(OpenFile, "Open file… (any type)", "upload", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste from clipboard", "clipboard", PasteKeys, InTextFields: true),
        new(CopyOutput, "Copy output", "copy", CopyOutputKeys, InTextFields: true),
        new(Download, "Download decoded file", "download", DownloadKeys, InTextFields: true),
        new(CopyDataUri, "Copy output as data: URI", "link", null),
        new(Clear, "Clear input", "trash", null, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("Base64", [
            new ShortcutRow("Convert now", RunKeys),
            new ShortcutRow("Switch encode / decode", SwitchModeKeys),
            new ShortcutRow("Use output as input", UseOutputKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Paste from clipboard", PasteKeys),
            new ShortcutRow("Copy output", CopyOutputKeys),
            new ShortcutRow("Download decoded file", DownloadKeys),
        ]),
    ];
}
