using DevTools.Core.Shell;

namespace DevTools.Core.Tests.Shell;

/// <summary>v1.14.0: Ctrl+N / ⌘N for New in the desktop window, Alt+N in a browser tab.</summary>
public class DesktopKeyboardTests
{
    // An action like Mermaid's "New diagram": Alt+N everywhere, Ctrl+N (⌘N) too in the desktop window.
    private static readonly ToolAction _new = new("new", "New diagram", "plus", new KeyChord("Alt+N"), DesktopKeys: DesktopKeyboard.New);

    [Theory]
    [InlineData(true, KeyPlatform.Windows, "Ctrl+N")]
    [InlineData(true, KeyPlatform.Mac, "⌘N")]
    [InlineData(false, KeyPlatform.Windows, "Alt+N")]
    [InlineData(false, KeyPlatform.Mac, "⌥N")]
    public void Display_picks_Ctrl_N_in_the_desktop_window_and_Alt_N_in_a_browser_tab(bool desktop, KeyPlatform platform, string expected)
    {
        Assert.Equal(expected, _new.KeysFor(desktop)!.ToDisplayString(platform));
    }

    [Fact]
    public void Desktop_window_binds_both_keys_and_a_browser_tab_only_the_browser_keys()
    {
        Assert.Equal(["Alt+N", "Mod+N"], _new.BoundKeys(desktopKeyboard: true).SelectMany(k => k.Combos(KeyPlatform.Windows)));
        Assert.Equal(["Alt+N"], _new.BoundKeys(desktopKeyboard: false).SelectMany(k => k.Combos(KeyPlatform.Windows)));
    }

    [Fact]
    public void An_action_without_desktop_keys_shows_its_own_keys_in_both_hosts()
    {
        var save = new ToolAction("save", "Save", null, new KeyChord("Mod+S"));

        Assert.Same(save.Keys, save.KeysFor(true));
        Assert.Same(save.Keys, save.KeysFor(false));
        Assert.Single(save.BoundKeys(true));
    }

    [Theory]
    [InlineData(KeyPlatform.Windows, "Browser shortcuts are off here: Ctrl+P, Ctrl+F outside an editor, F5, Ctrl+R, Alt+← / → and Ctrl+W do nothing. In a browser tab, New stays Alt+N.")]
    [InlineData(KeyPlatform.Mac, "Browser shortcuts are off here: ⌘P, ⌘F outside an editor, F5, ⌘R, ⌥← / → and ⌘W do nothing. In a browser tab, New stays ⌥N.")]
    public void Note_lists_the_blocked_keys_for_the_platform(KeyPlatform platform, string expected)
    {
        Assert.Equal(expected, DesktopKeyboard.Note(platform));
    }

    [Theory]
    [InlineData(AppChannel.Desktop, false, null, true)]
    [InlineData(AppChannel.Web, false, null, false)]
    [InlineData(AppChannel.Docker, false, null, false)]
    [InlineData(AppChannel.Web, true, "1", true)] // the test flag, Development only
    [InlineData(AppChannel.Web, false, "1", false)] // ignored in Production
    [InlineData(AppChannel.Web, true, "0", false)]
    public void Is_on_in_the_desktop_app_or_with_the_test_cookie_in_Development(AppChannel channel, bool development, string? cookie, bool expected)
    {
        Assert.Equal(expected, DesktopKeyboard.IsOn(channel, development, cookie));
    }
}
