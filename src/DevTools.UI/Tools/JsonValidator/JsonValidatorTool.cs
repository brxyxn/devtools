using DevTools.Core.Shell;

namespace DevTools.UI.Tools.JsonValidator;

/// <summary>The JSON Validator's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class JsonValidatorTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string Validate = "validate";
    public const string Format = "format";
    public const string NextProblem = "next-problem";
    public const string ToggleSchema = "toggle-schema";
    public const string CopyProblems = "copy-problems";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string ReadClipboard = "read-clipboard";
    public const string LoadSample = "load-sample";
    public const string Clear = "clear";

    public static readonly KeyChord ValidateKeys = new("Mod+Enter");
    public static readonly KeyChord NextProblemKeys = new("F8");
    public static readonly KeyChord FormatKeys = new("Mod+Shift+F");
    public static readonly KeyChord ToggleSchemaKeys = new("Mod+Shift+J");
    public static readonly KeyChord CopyProblemsKeys = new("Mod+Shift+C");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord ClearKeys = new("Mod+Shift+Backspace");

    public string Id => "json-validator";
    public string Title => "JSON Validator";
    public string Description => "Line and column for every error, optional JSON Schema";
    public string Group => "JSON";
    public string Icon => "validator";
    public string Route => "/tools/json-validator";
    public int Order => 20;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list. Every shortcut also fires while
    // the caret is in the editor (InTextFields) — Mod+Shift+C and Mod+Shift+Backspace would otherwise be left to
    // the text field by the shell's rule for editing keys.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(Validate, "Validate now", "validator", ValidateKeys, InTextFields: true),
        new(Format, "Format document", "braces", FormatKeys, InTextFields: true),
        new(NextProblem, "Go to next problem", "arrow-down", NextProblemKeys, InTextFields: true),
        new(ToggleSchema, "Toggle JSON Schema pane", "layers", ToggleSchemaKeys, InTextFields: true),
        new(CopyProblems, "Copy problems as text", "copy", CopyProblemsKeys, InTextFields: true),
        new(OpenFile, "Open JSON file…", "file", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste into editor", "clipboard", null),
        new(ReadClipboard, "Read from clipboard", "clipboard", null),
        new(LoadSample, "Load sample JSON", "file", null),
        new(Clear, "Clear input", "trash", ClearKeys, InTextFields: true, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("JSON Validator", [
            new ShortcutRow("Validate now", ValidateKeys),
            new ShortcutRow("Next problem", NextProblemKeys),
            new ShortcutRow("Format document", FormatKeys),
            new ShortcutRow("Toggle JSON Schema", ToggleSchemaKeys),
            new ShortcutRow("Copy problems", CopyProblemsKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Clear (with Undo)", ClearKeys),
        ]),
    ];
}
