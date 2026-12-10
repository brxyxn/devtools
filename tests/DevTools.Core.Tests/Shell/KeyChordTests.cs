using DevTools.Core.Shell;

namespace DevTools.Core.Tests.Shell;

public class KeyChordTests
{
    // DEV NOTE: [Theory] + [InlineData] is a table-driven test — Go's `for _, tc := range cases`
    // with t.Run, except each row is reported as its own test case.
    [Theory]
    [InlineData("Mod+Shift+L", KeyPlatform.Windows, "Ctrl+Shift+L")]
    [InlineData("Mod+Shift+L", KeyPlatform.Mac, "⌘⇧L")]
    [InlineData("Alt+1", KeyPlatform.Mac, "⌥1")]
    [InlineData("F1 / ?", KeyPlatform.Windows, "F1 / ?")]
    [InlineData("Mod++", KeyPlatform.Windows, "Ctrl++")]
    public void ToDisplayString_uses_platform_labels(string combo, KeyPlatform platform, string expected)
    {
        Assert.Equal(expected, new KeyChord(combo).ToDisplayString(platform));
    }

    [Fact]
    public void Mac_variant_is_used_only_on_mac()
    {
        var deleteLine = new KeyChord("Mod+Y", Mac: "Mod+Backspace");

        Assert.Equal("Ctrl+Y", deleteLine.ToDisplayString(KeyPlatform.Windows));
        Assert.Equal("⌘⌫", deleteLine.ToDisplayString(KeyPlatform.Mac));
    }

    [Fact]
    public void Labels_returns_one_list_per_alternative()
    {
        var labels = new KeyChord("Mod+K / F1").Labels(KeyPlatform.Mac);

        Assert.Equal(2, labels.Count);
        Assert.Equal(["⌘", "K"], labels[0]);
        Assert.Equal(["F1"], labels[1]);
    }

    [Fact]
    public void Records_compare_by_value()
    {
        // DEV NOTE: two separate instances are Equal because `record` generates value equality,
        // like comparing two Go structs with ==. A plain `class` would compare references.
        Assert.Equal(new KeyChord("Mod+K"), new KeyChord("Mod+K"));
    }

    [Theory]
    [InlineData("shift+mod+k", KeyPlatform.Windows, "Mod+Shift+K")]
    [InlineData("Alt+Shift+ArrowUp", KeyPlatform.Mac, "Alt+Shift+ArrowUp")]
    [InlineData("Shift+Alt+ArrowUp", KeyPlatform.Mac, "Alt+Shift+ArrowUp")]
    [InlineData("Mod++", KeyPlatform.Windows, "Mod++")]
    [InlineData("?", KeyPlatform.Windows, "?")]
    [InlineData("Ctrl+Shift+M", KeyPlatform.Windows, "Mod+Shift+M")] // Ctrl is Mod on Windows/Linux…
    [InlineData("Ctrl+Shift+M", KeyPlatform.Mac, "Ctrl+Shift+M")]    // …but a separate key (⌃) on macOS
    public void Canonical_orders_modifiers_and_normalises_case(string combo, KeyPlatform platform, string expected)
    {
        Assert.Equal(expected, KeyChord.Canonical(combo, platform));
    }

    [Fact]
    public void Combos_lists_each_alternative_for_the_platform()
    {
        Assert.Equal(["F1", "?"], new KeyChord("F1 / ?").Combos(KeyPlatform.Windows));
        Assert.Equal(["Mod+Backspace"], new KeyChord("Mod+Y", Mac: "Mod+Backspace").Combos(KeyPlatform.Mac));
    }

    [Theory]
    [InlineData("Mod+K", true)]
    [InlineData("Alt+1", true)]
    [InlineData("F1", true)]
    [InlineData("F12", true)]
    [InlineData("?", false)]
    [InlineData("Shift+A", false)]
    [InlineData("Escape", false)]
    [InlineData("Mod+Z", false)] // the field's own undo
    [InlineData("Mod+Shift+Z", false)]
    [InlineData("Mod+V", false)]
    [InlineData("Mod+Shift+ArrowRight", false)] // select to the end of the word
    [InlineData("Alt+Shift+ArrowUp", false)]
    [InlineData("Mod+Enter", true)]
    [InlineData("Mod+Shift+U", true)]
    public void SafeInTextFields_only_for_keys_that_never_type_text(string combo, bool expected)
    {
        Assert.Equal(expected, KeyChord.SafeInTextFields(combo));
    }
}
