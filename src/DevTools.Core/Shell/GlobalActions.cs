namespace DevTools.Core.Shell;

/// <summary>
/// The shell's own commands. The palette, the shortcut help and the key bindings are all built from this one
/// list, so a shortcut that is shown is always a shortcut that works (a flaw in the earlier projects).
/// </summary>
public static class GlobalActions
{
    // DEV NOTE: `const string` is a compile-time constant (Go `const`). Ids are constants so the shell's
    // dispatcher can `switch` on them without typos.
    public const string Palette = "palette";
    public const string Theme = "theme";
    public const string Settings = "settings";
    public const string AiSettings = "ai-settings";
    public const string VoiceSettings = "voice-settings";
    public const string Updates = "updates";
    public const string Shortcuts = "shortcuts";
    public const string Sidebar = "sidebar";

    /// <summary>Prefix for the Alt+1…0 tool jumps: <c>"jump:diff"</c>.</summary>
    public const string JumpPrefix = "jump:";

    /// <summary>The global actions, in palette order.</summary>
    public static IReadOnlyList<ToolAction> All { get; } =
    [
        new(Palette, "Open command palette", "command", new KeyChord("Mod+K")),
        new(Theme, "Toggle dark / light theme", "sun", new KeyChord("Mod+Shift+L")),
        new(Settings, "Open Settings", "settings", new KeyChord("Mod+,")),
        new(AiSettings, "Settings: AI providers", "sparkles", null),
        new(VoiceSettings, "Settings: Voice and microphone", "mic", null),
        new(Updates, "Check for updates", "refresh", null),
        new(Shortcuts, "Keyboard shortcuts", "keyboard", new KeyChord("F1 / ?")),
        new(Sidebar, "Toggle sidebar", "sidebar", new KeyChord("Mod+B")),
    ];

    /// <summary>Shown in the palette? The palette's own shortcut is not listed inside the palette.</summary>
    public static bool InPalette(ToolAction action) => action.Id != Palette;

    /// <summary>The jump shortcut for the tool at <paramref name="index"/> (0-based): Alt+1 … Alt+9, Alt+0; null after ten.</summary>
    public static KeyChord? JumpKeys(int index) => index switch
    {
        < 9 => new KeyChord($"Alt+{index + 1}"),
        9 => new KeyChord("Alt+0"),
        _ => null,
    };

    /// <summary>Close the open dialog, drawer or navigation. Handled by the key listener itself, listed for the help dialog.</summary>
    public static KeyChord Close { get; } = new("Escape");
}
