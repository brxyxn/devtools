using Bunit;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using Microsoft.Extensions.Hosting;

namespace DevTools.UI.Tests;

public class HomeTests : ShellTestContext
{
    [Fact]
    public void Shows_the_title_and_every_tool_with_its_jump_keys()
    {
        var layout = RenderHome();

        Assert.Equal("Home", layout.Find(".topbar h1").TextContent);
        var card = layout.Find(".tool-card");
        Assert.Contains("Sample Tool", card.TextContent);
        Assert.Equal("Alt1", card.QuerySelector(".tk")!.TextContent.Replace("\n", "").Replace(" ", ""));
    }

    [Fact]
    public void Welcome_callout_can_be_dismissed_for_good()
    {
        var layout = RenderHome();
        Assert.Contains("Welcome to DevTools", layout.Markup);

        layout.Fire(c => c.FindAll(".callout button").Single(b => b.TextContent == "Got it"), e => e.Click());

        Assert.DoesNotContain("Welcome to DevTools", layout.Markup);
        Assert.Equal(true, Settings.Values[SettingKeys.WelcomeDismissed]);
    }

    [Fact]
    public void Code_editor_demo_is_hidden_outside_development()
    {
        var layout = RenderHome();

        Assert.Empty(layout.FindAll(".code-editor"));
        Assert.Empty(EditorJs.Invocations["create"]);
    }

    [Fact]
    public void Development_shows_the_code_editor_demo_and_its_keymap_in_shortcut_help()
    {
        Environment.EnvironmentName = Environments.Development;

        var layout = RenderHome();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Shortcuts));

        Assert.Single(layout.FindAll(".code-editor"));
        Assert.Single(EditorJs.Invocations["create"]);
        Assert.Contains(EditorKeymap.Group.Title, layout.Find(".shortcut-dialog").TextContent);
    }
}
