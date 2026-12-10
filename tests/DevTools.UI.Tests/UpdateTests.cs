using Bunit;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.Core.Updates;
using DevTools.UI.Shell;

namespace DevTools.UI.Tests;

/// <summary>Settings → Updates and the update banner, against a fake updater.</summary>
public class UpdateTests : ShellTestContext
{
    private static readonly UpdateState _downloaded =
        new(UpdateStatus.Ready, "0.1.1", ReleaseFeed.ReleaseUrl("0.1.1"), Progress: 100);

    private static readonly UpdateState _available =
        new(UpdateStatus.Available, "0.1.1", ReleaseFeed.ReleaseUrl("0.1.1"));

    [Fact]
    public void Palette_action_opens_settings_and_checks()
    {
        Updates.NextCheck = _available;
        var layout = RenderHome();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Updates));

        Assert.Equal(1, Updates.Checks);
        Assert.Equal("Version 0.1.1 is available.", layout.Find("#update-status").TextContent);
    }

    [Fact]
    public void Check_button_reports_up_to_date()
    {
        var layout = OpenSettings();
        Assert.Equal("Not checked yet.", layout.Find("#update-status").TextContent);

        layout.Find("#check-updates").Click();

        Assert.StartsWith("Last checked today at ", layout.Find("#update-status").TextContent);
        Assert.EndsWith("you’re up to date.", layout.Find("#update-status").TextContent);
    }

    [Fact]
    public void A_failed_check_shows_why()
    {
        Updates.NextCheck = new UpdateState(UpdateStatus.Failed, Message: "No release found. While the repository is private, add a GitHub token below.");
        var layout = OpenSettings();

        layout.Find("#check-updates").Click();

        Assert.Contains("add a GitHub token", layout.Find("#update-status").TextContent);
        Assert.Empty(layout.FindAll(".banner"));
    }

    [Fact]
    public void Desktop_banner_restarts_to_update()
    {
        Channel = AppChannel.Desktop;
        Updates.CanRestartToUpdate = true;
        var layout = RenderHome();
        Assert.Empty(layout.FindAll(".banner"));

        Updates.Set(_downloaded); // the background download finishing

        var banner = layout.Find(".banner");
        Assert.Contains("DevTools 0.1.1 is ready.", banner.TextContent);
        layout.Fire(c => c.Find(".banner").QuerySelectorAll("button").Single(b => b.TextContent.Contains("What’s new")), e => e.Click());
        layout.Fire(c => c.Find(".banner").QuerySelectorAll("button").Single(b => b.TextContent.Contains("Restart to update")), e => e.Click());
        Assert.Equal(1, Updates.ReleaseNotesOpened);
        Assert.Equal(1, Updates.Restarts);
    }

    [Fact]
    public void Docker_banner_links_to_the_release_and_has_no_restart()
    {
        Channel = AppChannel.Docker;
        Updates.Set(_available);

        var banner = RenderHome().Find(".banner");

        Assert.Contains("Pull ghcr.io/brxyxn/devtools:latest to update.", banner.TextContent);
        Assert.Equal("https://github.com/brxyxn/devtools/releases/tag/v0.1.1", banner.QuerySelector("a")!.GetAttribute("href"));
        Assert.DoesNotContain("Restart", banner.TextContent);
    }

    [Fact]
    public void Later_hides_the_banner_until_next_launch()
    {
        Updates.Set(_available);
        var layout = RenderHome();

        layout.Fire(c => c.Find(".banner").QuerySelectorAll("button").Single(b => b.TextContent == "Later"), e => e.Click());

        Assert.Empty(layout.FindAll(".banner"));
        Assert.Contains("remind you at next launch", layout.Find(".toast").TextContent);
    }

    [Fact]
    public void Check_at_launch_switch_is_saved()
    {
        var layout = OpenSettings();
        Assert.True(layout.Find("#check-at-launch").HasAttribute("checked"));

        layout.Find("#check-at-launch").Change(false);

        Assert.Equal(false, Settings.Values[SettingKeys.UpdatesCheckAtLaunch]);
    }

    private IRenderedComponent<MainLayout> OpenSettings()
    {
        var layout = RenderHome();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Settings));
        return layout;
    }
}
