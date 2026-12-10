namespace DevTools.Core.Shell;

/// <summary>
/// The GoLand-style keymap of every code editor, as shown in the shortcut help. <c>DevTools.UI/Scripts/keymap.js</c>
/// binds the same keys in Monaco; <c>EditorKeymapSyncTests</c> fails when the two differ (same rows as
/// <c>DT.editorKeymap</c> in the mockup).
/// </summary>
public static class EditorKeymap
{
    public static ShortcutGroup Group { get; } = new("Code editor (GoLand keymap)",
    [
        new("Duplicate line", new KeyChord("Mod+D")),
        new("Delete line", new KeyChord("Mod+Y", Mac: "Mod+Backspace")),
        new("Move line up / down", new KeyChord("Alt+Shift+ArrowUp / Alt+Shift+ArrowDown")),
        new("Extend selection", new KeyChord("Mod+W", Mac: "Alt+ArrowUp")),
        new("Shrink selection", new KeyChord("Mod+Shift+W", Mac: "Alt+ArrowDown")),
        new("Toggle line comment", new KeyChord("Mod+/")),
        new("Go to matching brace", new KeyChord("Ctrl+Shift+M")),
        new("Fold / unfold", new KeyChord("Mod+- / Mod+=")),
        new("Go to line", new KeyChord("Mod+G", Mac: "Mod+L")),
        new("Find / replace", new KeyChord("Mod+F / Mod+R")),
        new("JSON structure outline", new KeyChord("Mod+F12")),
    ]);
}
