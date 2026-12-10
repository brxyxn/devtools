using DevTools.Core.Shell;

namespace DevTools.UI.Tools.RegexChecker;

/// <summary>The Regex Checker's entry in the tool registry: sidebar, palette, shortcut help.</summary>
public sealed class RegexCheckerTool : IToolModule
{
    // Action ids: the page matches on these.
    public const string FocusPattern = "focus-pattern";
    public const string NextMatch = "next-match";
    public const string PreviousMatch = "previous-match";
    public const string ToggleIgnoreCase = "toggle-ignorecase";
    public const string ToggleMultiline = "toggle-multiline";
    public const string ToggleSingleline = "toggle-singleline";
    public const string ToggleExplicitCapture = "toggle-explicitcapture";
    public const string ToggleIgnorePatternWhitespace = "toggle-ignorepatternwhitespace";
    public const string ToggleRightToLeft = "toggle-righttoleft";
    public const string ToggleReplace = "toggle-replace";
    public const string CopyCSharp = "copy-csharp";
    public const string CopyCsv = "copy-csv";
    public const string CopyResult = "copy-result";
    public const string OpenFile = "open-file";
    public const string Paste = "paste";
    public const string ChangeTimeout = "change-timeout";
    public const string Clear = "clear";

    // DEV NOTE: Alt+letter shortcuts are matched on the physical key (KeyboardEvent.code "KeyI") by shell.js, because
    // on macOS ⌥I types a dead key (ˆ) and e.key is not "i". Focus pattern and Toggle replace use Alt, not Mod+L /
    // Mod+R, which the shared editor keymap already uses (Go to line on macOS, Replace).
    public static readonly KeyChord FocusPatternKeys = new("Alt+P");
    public static readonly KeyChord NextMatchKeys = new("F3");
    public static readonly KeyChord PreviousMatchKeys = new("Shift+F3");
    public static readonly KeyChord IgnoreCaseKeys = new("Alt+I");
    public static readonly KeyChord MultilineKeys = new("Alt+M");
    public static readonly KeyChord SinglelineKeys = new("Alt+S");
    public static readonly KeyChord ExplicitCaptureKeys = new("Alt+N");
    public static readonly KeyChord IgnorePatternWhitespaceKeys = new("Alt+X");
    public static readonly KeyChord ToggleReplaceKeys = new("Alt+R");
    public static readonly KeyChord CopyCSharpKeys = new("Mod+Shift+C");
    public static readonly KeyChord OpenFileKeys = new("Mod+O");
    public static readonly KeyChord PasteKeys = new("Mod+Shift+V");

    public string Id => "regex";
    public string Title => "Regex Checker";
    public string Description => "Live matches, groups and replace — on the real .NET engine";
    public string Group => "Text";
    public string Icon => "regex";
    public string Route => "/tools/regex";
    public int Order => 70;

    // Palette order follows the spec's "Command palette actions" list. Every shortcut is InTextFields: they must work
    // while the caret is in the pattern or test-text editor (F3 overrides Monaco's find-next while this tool is open).
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(FocusPattern, "Focus pattern", "regex", FocusPatternKeys, InTextFields: true),
        new(NextMatch, "Next match", "arrow-down", NextMatchKeys, InTextFields: true),
        new(PreviousMatch, "Previous match", "arrow-up", PreviousMatchKeys, InTextFields: true),
        new(ToggleIgnoreCase, "Toggle IgnoreCase", "type", IgnoreCaseKeys, InTextFields: true),
        new(ToggleMultiline, "Toggle Multiline", "list", MultilineKeys, InTextFields: true),
        new(ToggleSingleline, "Toggle Singleline", "wrap", SinglelineKeys, InTextFields: true),
        new(ToggleExplicitCapture, "Toggle ExplicitCapture", "braces", ExplicitCaptureKeys, InTextFields: true),
        new(ToggleIgnorePatternWhitespace, "Toggle IgnorePatternWhitespace", "minifier", IgnorePatternWhitespaceKeys, InTextFields: true),
        new(ToggleRightToLeft, "Toggle RightToLeft", "chevron-left", null),
        new(ToggleReplace, "Toggle replace preview", "swap", ToggleReplaceKeys, InTextFields: true),
        new(CopyCSharp, "Copy as C# (new Regex(…))", "copy", CopyCSharpKeys, InTextFields: true),
        new(CopyCsv, "Copy matches as CSV", "copy", null),
        new(CopyResult, "Copy replace result", "copy", null),
        new(OpenFile, "Open test text from file…", "upload", OpenFileKeys, InTextFields: true),
        new(Paste, "Paste test text from clipboard", "clipboard", PasteKeys, InTextFields: true),
        new(ChangeTimeout, "Change match timeout…", "clock", null),
        new(Clear, "Clear pattern and text", "trash", null, Undoable: true),
    ];

    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("Regex Checker", [
            new ShortcutRow("Focus pattern", FocusPatternKeys),
            new ShortcutRow("Next match", NextMatchKeys),
            new ShortcutRow("Previous match", PreviousMatchKeys),
            new ShortcutRow("IgnoreCase", IgnoreCaseKeys),
            new ShortcutRow("Multiline", MultilineKeys),
            new ShortcutRow("Singleline", SinglelineKeys),
            new ShortcutRow("ExplicitCapture", ExplicitCaptureKeys),
            new ShortcutRow("IgnorePatternWhitespace", IgnorePatternWhitespaceKeys),
            new ShortcutRow("Toggle replace preview", ToggleReplaceKeys),
            new ShortcutRow("Copy as C#", CopyCSharpKeys),
            new ShortcutRow("Open file", OpenFileKeys),
            new ShortcutRow("Paste test text", PasteKeys),
        ]),
    ];
}
