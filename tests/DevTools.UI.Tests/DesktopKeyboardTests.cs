using Bunit;
using DevTools.Core.Mermaid;
using DevTools.Core.Shell;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Mermaid;
using DevTools.UI.Tools.Tracker;
using Microsoft.Extensions.DependencyInjection;

namespace DevTools.UI.Tests;

/// <summary>
/// v1.14.0, the desktop window's keyboard: Ctrl+N / ⌘N for New in Mermaid and the Daily Tracker, its key hints, and the
/// Shortcuts dialog's Desktop window column. A browser tab keeps Alt+N / N and the dialog it had.
/// </summary>
public class DesktopKeyboardTests : ShellTestContext
{
    // What App.razor decides from the channel; RenderShell starts below Routes, so tests set it directly.
    private void UseDesktopWindow(bool desktop, KeyPlatform platform = KeyPlatform.Windows)
    {
        Shell.DesktopKeyboard = desktop;
        Shell.Platform = platform;
    }

    private IRenderedComponent<MainLayout> RenderMermaidWithDrawer()
    {
        var row = Diagrams.Seed("checkout-flow", MermaidSource.Templates.First(t => t.Id == "flowchart").Source);
        ToolState.Values[$"{MermaidPage.ToolId}/{MermaidPage.UiKey}"] = new MermaidUi(row.Id);
        var layout = RenderShell<MermaidPage>();
        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("#mm-new")));
        return layout;
    }

    [Theory]
    [InlineData(true, KeyPlatform.Windows, "Ctrl+N", "Control+N Alt+N")]
    [InlineData(true, KeyPlatform.Mac, "⌘N", "Meta+N Alt+N")]
    [InlineData(false, KeyPlatform.Windows, "Alt+N", "Alt+N")]
    [InlineData(false, KeyPlatform.Mac, "⌥N", "Alt+N")]
    public void Mermaid_new_tooltip_shows_the_keys_for_the_host(bool desktop, KeyPlatform platform, string keys, string ariaKeys)
    {
        UseDesktopWindow(desktop, platform);

        var layout = RenderMermaidWithDrawer();

        var button = layout.Find("#mm-new");
        Assert.Equal("New diagram", button.QuerySelector(".tip.tip-keys .tip-label")!.TextContent);
        Assert.Equal(keys, button.QuerySelector(".tip.tip-keys .tip-shortcut")!.TextContent);
        Assert.Equal(ariaKeys, button.GetAttribute("aria-keyshortcuts"));
        Assert.Null(button.GetAttribute("data-tip")); // one tooltip, not the plain one as well
    }

    [Theory]
    [InlineData(true, KeyPlatform.Windows, "CtrlN")]
    [InlineData(true, KeyPlatform.Mac, "⌘N")]
    [InlineData(false, KeyPlatform.Windows, "N")]
    public void Tracker_quick_add_hint_shows_the_keys_for_the_host(bool desktop, KeyPlatform platform, string keys)
    {
        UseDesktopWindow(desktop, platform);
        var layout = RenderShell<TrackerPage>();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.NewTask));

        layout.WaitForAssertion(() => Assert.Equal(keys, string.Concat(layout.FindAll(".quick-add kbd").Select(k => k.TextContent))));
    }

    [Fact]
    public void Desktop_window_binds_Ctrl_N_for_New_and_keeps_Alt_N_and_N()
    {
        UseDesktopWindow(true);
        RenderMermaidWithDrawer();

        var mermaid = Services.GetRequiredService<ShellCommands>().Bindings();

        Assert.Contains(new KeyBinding("Mod+N", MermaidTool.New, Global: false, InTextFields: true), mermaid);
        Assert.Contains(new KeyBinding("Alt+N", MermaidTool.New, Global: false, InTextFields: true), mermaid);
    }

    [Fact]
    public void Tracker_Ctrl_N_works_while_typing_and_N_does_not()
    {
        UseDesktopWindow(true);
        RenderShell<TrackerPage>();

        var bindings = Services.GetRequiredService<ShellCommands>().Bindings();

        // InTextFields: Ctrl+N fires in the Assistant composer; N alone still types there.
        Assert.Contains(new KeyBinding("Mod+N", TrackerTool.NewTask, Global: false, InTextFields: true), bindings);
        Assert.Contains(new KeyBinding("N", TrackerTool.NewTask, Global: false, InTextFields: false), bindings);
    }

    [Fact]
    public void Browser_tab_does_not_bind_Ctrl_N()
    {
        UseDesktopWindow(false);
        RenderShell<TrackerPage>();

        var bindings = Services.GetRequiredService<ShellCommands>().Bindings();

        Assert.DoesNotContain(bindings, b => b.Combo == "Mod+N");
    }

    [Fact]
    public void Ctrl_N_in_the_desktop_window_opens_quick_add()
    {
        UseDesktopWindow(true);
        var layout = RenderShell<TrackerPage>();
        var binding = Services.GetRequiredService<ShellCommands>().Bindings().Single(b => b.Combo == "Mod+N");

        layout.InvokeAsync(() => layout.Instance.OnShortcut(binding.Id));

        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("#quick-add")));
    }

    [Theory]
    [InlineData(true, KeyPlatform.Windows, "Ctrl+N")]
    [InlineData(true, KeyPlatform.Mac, "⌘N")]
    [InlineData(false, KeyPlatform.Windows, "Alt+N")]
    public void Palette_shows_the_new_keys_for_the_host(bool desktop, KeyPlatform platform, string keys)
    {
        UseDesktopWindow(desktop, platform);
        var layout = RenderMermaidWithDrawer();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Palette));

        var row = layout.FindAll(".palette-item").Single(i => i.QuerySelector(".label")!.TextContent == "New diagram");
        var shown = string.Join(platform == KeyPlatform.Mac ? "" : "+", row.QuerySelectorAll(".keys kbd").Select(k => k.TextContent));
        Assert.Equal(keys, shown);
    }

    [Theory]
    [InlineData(KeyPlatform.Windows, "Ctrl+P")]
    [InlineData(KeyPlatform.Mac, "⌘P")]
    public void Shortcut_help_has_a_desktop_window_column_after_the_tool_column(KeyPlatform platform, string printKeys)
    {
        UseDesktopWindow(true, platform);
        var layout = RenderMermaidWithDrawer();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Shortcuts));

        var titles = layout.FindAll(".shortcuts section h4").Select(h => h.TextContent).ToList();
        Assert.Equal(["Global", "Mermaid Editor", "Desktop window"], titles.Take(3));
        var column = layout.FindAll(".shortcuts section")[2];
        Assert.Equal(["New diagram / task"], column.QuerySelectorAll(".sc-row > span:first-child").Select(r => r.TextContent));
        Assert.Equal(DesktopKeyboard.Note(platform), column.QuerySelector("#sc-desktop-note")!.TextContent);
        Assert.Contains(printKeys, column.QuerySelector("#sc-desktop-note")!.TextContent);
    }

    [Fact]
    public void Shortcut_help_in_a_browser_tab_has_no_desktop_window_column()
    {
        UseDesktopWindow(false);
        var layout = RenderMermaidWithDrawer();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Shortcuts));

        Assert.DoesNotContain("Desktop window", layout.FindAll(".shortcuts section h4").Select(h => h.TextContent));
        Assert.Empty(layout.FindAll("#sc-desktop-note"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shell_js_is_told_whether_to_block_browser_shortcuts(bool desktop)
    {
        UseDesktopWindow(desktop);
        Environment.EnvironmentName = "Development";

        RenderHome();

        var options = ShellJs.Invocations["init"].Single().Arguments[1]!;
        Assert.Equal(desktop, options.GetType().GetProperty("desktopKeyboard")!.GetValue(options));
        Assert.Equal(true, options.GetType().GetProperty("allowDevTools")!.GetValue(options));
    }
}
