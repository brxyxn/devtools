namespace DevTools.Core.Shell;

/// <summary>Which keyboard labels to show. Linux uses the same labels as Windows.</summary>
public enum KeyPlatform
{
    Windows,
    Mac,
}

/// <summary>
/// A keyboard shortcut, written once with <c>Mod</c> for "Ctrl on Windows/Linux, ⌘ on macOS".
/// Example: <c>new KeyChord("Mod+Shift+J")</c>, or a different combination per platform:
/// <c>new KeyChord("Mod+Y", Mac: "Mod+Backspace")</c>.
/// Alternatives are separated by " / " (<c>"F1 / ?"</c>).
/// </summary>
// DEV NOTE: a positional `record` gives us a constructor, read-only properties, value equality and
// ToString() from one line. `sealed` means no subclassing — the default in Go, opt-in in C#.
// `string? Mac = null` is an optional parameter with a default; the `?` marks it nullable, and the
// compiler (Nullable=enable) warns if we use it without a null check, like TS's strictNullChecks.
public sealed record KeyChord(string Windows, string? Mac = null)
{
    /// <summary>The combination for the given platform, still using the <c>Mod</c> placeholder.</summary>
    public string For(KeyPlatform platform) => platform == KeyPlatform.Mac ? Mac ?? Windows : Windows;

    /// <summary>
    /// Display labels: one inner list of keys per alternative.
    /// <c>"Mod+Shift+L"</c> → Windows <c>[["Ctrl","Shift","L"]]</c>, Mac <c>[["⌘","⇧","L"]]</c>.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Labels(KeyPlatform platform) =>
        KeyLabels.Split(For(platform)).Select(keys => (IReadOnlyList<string>)keys.Select(k => KeyLabels.Label(k, platform)).ToList()).ToList();

    /// <summary>Single-line text, e.g. for a tooltip: "Ctrl+Shift+L" or "⌘⇧L".</summary>
    public string ToDisplayString(KeyPlatform platform) =>
        string.Join(" / ", Labels(platform).Select(keys => string.Join(platform == KeyPlatform.Mac ? "" : "+", keys)));

    /// <summary>
    /// The combinations to bind on <paramref name="platform"/>, one per alternative, in canonical form
    /// (see <see cref="Canonical"/>). This is what the browser-side key handler compares key presses against.
    /// </summary>
    public IReadOnlyList<string> Combos(KeyPlatform platform) =>
        KeyLabels.Split(For(platform)).Select(keys => Canonical(string.Join("+", keys), platform)).ToList();

    /// <summary>
    /// Normalises a combination so two spellings of the same keys compare equal: modifiers in the order
    /// Mod, Ctrl, Alt, Shift, then the key; single letters upper-case. <c>"shift+mod+k"</c> → <c>"Mod+Shift+K"</c>.
    /// On Windows/Linux the Ctrl key <em>is</em> Mod, so <c>"Ctrl+Shift+M"</c> → <c>"Mod+Shift+M"</c> there;
    /// on macOS Ctrl (⌃) and Mod (⌘) are different keys. <c>shell.js</c> builds the same form from a keyboard event.
    /// </summary>
    public static string Canonical(string combo, KeyPlatform platform)
    {
        if (combo is "+" or "?")
        {
            return combo;
        }

        var parts = combo.Split('+', StringSplitOptions.TrimEntries);
        // A trailing empty part means the key itself is "+" ("Mod++").
        var key = parts[^1].Length == 0 ? "+" : parts[^1];
        var modifiers = parts[..^1].Where(p => p.Length > 0).Select(Capitalise)
            .Select(m => m == "Ctrl" && platform == KeyPlatform.Windows ? "Mod" : m)
            .ToHashSet(StringComparer.Ordinal);

        // DEV NOTE: a collection expression `[...]` builds the list; `..` spreads another sequence into it,
        // like `[...a, b]` in TypeScript.
        string[] ordered = [.. _modifierOrder.Where(modifiers.Contains), key.Length == 1 ? key.ToUpperInvariant() : Capitalise(key)];
        return string.Join("+", ordered);
    }

    /// <summary>
    /// Whether a canonical combo may fire while the user is typing: yes when it uses Mod, Ctrl or Alt, or is a
    /// function key (F1…F12), because those never type a character. "?" or a bare letter must not steal typing.
    /// </summary>
    public static bool SafeInTextFields(string canonicalCombo)
    {
        var parts = canonicalCombo.Split('+');
        // Undo/redo, clipboard and select-all, and modified arrows/Home/End/Backspace/Delete edit or move the caret in
        // a text field. A page shortcut on them (the tracker's Mod+Z "Undo last AI action", Mod+Shift+→) must leave
        // them to the field while typing.
        if (_textEditingKeys.Contains(parts[^1]) || (parts.Length > 1 && parts[0] == "Mod" && parts[^1] is "Z" or "Y" or "A" or "C" or "V" or "X"))
        {
            return false;
        }

        if (parts.Length > 1 && parts[..^1].Any(m => m is "Mod" or "Ctrl" or "Alt"))
        {
            return true;
        }

        var key = parts[^1];
        return key.Length >= 2 && key[0] == 'F' && key[1..].All(char.IsAsciiDigit);
    }

    private static readonly string[] _modifierOrder = ["Mod", "Ctrl", "Alt", "Shift"];

    private static readonly HashSet<string> _textEditingKeys =
        new(["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End", "Backspace", "Delete"], StringComparer.Ordinal);

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>Key-name → label tables. Ported from the Phase 0 mockups' <c>keyLabel()</c>; the key chips in the Penpot design use these labels.</summary>
public static class KeyLabels
{
    // DEV NOTE: `static readonly` = initialised once per process and never reassigned (like a Go
    // package-level var you promise not to touch). `new(...)` is target-typed: the type comes from the
    // left side. `{ ["k"] = "v" }` is an index initializer — Go's map literal `map[string]string{"k": "v"}`.
    // StringComparer.Ordinal = compare raw chars, the predictable choice for identifiers.
    private static readonly Dictionary<string, string> _mac = new(StringComparer.Ordinal)
    {
        ["Mod"] = "⌘",
        ["Shift"] = "⇧",
        ["Alt"] = "⌥",
        ["Ctrl"] = "⌃",
        ["Enter"] = "↵",
        ["Backspace"] = "⌫",
        ["Delete"] = "⌦",
        ["Escape"] = "Esc",
        ["ArrowUp"] = "↑",
        ["ArrowDown"] = "↓",
        ["ArrowLeft"] = "←",
        ["ArrowRight"] = "→",
        ["Tab"] = "⇥",
        ["Space"] = "Space",
    };

    private static readonly Dictionary<string, string> _windows = new(StringComparer.Ordinal)
    {
        ["Mod"] = "Ctrl",
        ["Shift"] = "Shift",
        ["Alt"] = "Alt",
        ["Ctrl"] = "Ctrl",
        ["Enter"] = "Enter",
        ["Backspace"] = "Backspace",
        ["Delete"] = "Del",
        ["Escape"] = "Esc",
        ["ArrowUp"] = "↑",
        ["ArrowDown"] = "↓",
        ["ArrowLeft"] = "←",
        ["ArrowRight"] = "→",
        ["Tab"] = "Tab",
        ["Space"] = "Space",
    };

    public static string Label(string key, KeyPlatform platform) =>
        (platform == KeyPlatform.Mac ? _mac : _windows).TryGetValue(key, out var label) ? label : key;

    /// <summary>"Mod+K / F1" → [["Mod","K"], ["F1"]]. A lone "+" is the plus key, not a separator.</summary>
    public static IEnumerable<string[]> Split(string combo) =>
        combo.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Select(part => part == "+" ? ["+"] : part.Split('+'));
}
