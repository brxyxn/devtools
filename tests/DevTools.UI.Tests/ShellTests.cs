using Bunit;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.UI.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace DevTools.UI.Tests;

public class ShellTests : ShellTestContext
{
    [Fact]
    public void Registered_tool_appears_in_sidebar_and_palette_without_shell_changes()
    {
        var layout = RenderHome();

        Assert.Contains(layout.FindAll(".sidebar .nav-item"), n => n.TextContent.Contains("Sample Tool"));
        Assert.Contains(layout.FindAll(".nav-label"), n => n.TextContent == "Testing");

        layout.Find(".sidebar-search").Click();

        var tools = PaletteItems(layout, "Tools");
        Assert.Equal(["Home", "Sample Tool", "Daily Tracker", "JSON Validator", "JSON Viewer", "JSON Minifier", "JSON Normalizer", "Base64", "UUID Generator", "Regex Checker", "Diff Viewer", "Mermaid Editor"], tools); // real tools are registered like the host does
    }

    [Fact]
    public void Palette_lists_page_actions_first_then_global_actions()
    {
        var layout = RenderShell<SampleToolPage>();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Palette));

        var actions = PaletteItems(layout, "Actions");
        Assert.Equal("Run the sample", actions[0]);
        Assert.Contains("Toggle sidebar", actions);
        Assert.DoesNotContain("Open command palette", actions); // the palette does not list itself
    }

    [Fact]
    public void Palette_filters_and_highlights_and_Enter_runs_the_selection()
    {
        var layout = RenderShell<SampleToolPage>();
        layout.Find(".sidebar-search").Click();

        layout.Find("#palette-q").Input("run samp");

        var item = layout.Find(".palette-item.is-sel");
        Assert.Equal("Run the sample", item.QuerySelector(".label")!.TextContent);
        Assert.Equal(["Run", "samp"], item.QuerySelectorAll("mark").Select(m => m.TextContent));

        layout.Find("#palette-q").KeyDown("Enter");

        Assert.Equal(ShellOverlay.None, Shell.Overlay);
        Assert.Equal("Runs: 1", layout.Find("#runs").TextContent);
    }

    [Fact]
    public void Palette_shows_an_empty_message_when_nothing_matches()
    {
        var layout = RenderHome();
        layout.Find(".sidebar-search").Click();

        layout.Find("#palette-q").Input("zzz");

        Assert.Contains("No commands match", layout.Find(".palette-empty").TextContent);
    }

    [Fact]
    public void Mod_K_toggles_the_palette_and_Escape_closes_overlays()
    {
        var layout = RenderHome();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Palette));
        Assert.NotNull(layout.Find(".palette"));

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Palette));
        Assert.Empty(layout.FindAll(".palette"));

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Settings));
        layout.InvokeAsync(layout.Instance.OnEscape);
        Assert.Empty(layout.FindAll(".drawer"));
    }

    [Fact]
    public void Theme_toggle_sets_the_theme_in_the_page_and_saves_it()
    {
        var layout = RenderHome();

        layout.Find("button[aria-label='Toggle theme']").Click();

        Assert.Equal("light", ShellJs.Invocations["setTheme"].Last().Arguments[0]);
        Assert.Equal(ThemePreference.Light, Shell.ThemePreference);
        Assert.Equal(ThemePreference.Light, Settings.Values[SettingKeys.Theme]);
        Assert.Equal("Dark theme", layout.Find("button[aria-label='Toggle theme']").GetAttribute("data-tip"));
    }

    [Fact]
    public void Settings_theme_buttons_select_system()
    {
        var layout = RenderHome();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Settings));

        layout.Fire(c => c.FindAll(".seg button").Single(b => b.TextContent == "System"), e => e.Click());

        Assert.Equal("system", ShellJs.Invocations["setTheme"].Last().Arguments[0]);
        Assert.Equal(ThemePreference.System, Settings.Values[SettingKeys.Theme]);
        Assert.Equal("true", layout.FindAll(".seg button").Single(b => b.TextContent == "System").GetAttribute("aria-checked"));
    }

    [Fact]
    public void Settings_data_backs_up_and_shows_size_and_last_backup()
    {
        var layout = RenderHome();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Settings));

        Assert.Equal("4.2 MB · no backups yet", layout.Find("#data-status").TextContent);
        Assert.DoesNotContain(layout.FindAll("button"), b => b.TextContent.Contains("Open folder"));

        layout.Find("#backup-now").Click();

        Assert.Equal(1, Data.Backups);
        Assert.StartsWith("4.2 MB · last backup 1 Dec 2026", layout.Find("#data-status").TextContent);
        Assert.Contains("Backed up to devtools.db.bak-0.1.0-20261201T093000Z", layout.Find(".toast").TextContent);
    }

    [Fact]
    public void Settings_data_offers_open_folder_only_in_the_desktop_app()
    {
        // DEV NOTE: the last registration of a type wins when one instance is requested, so this replaces the
        // base class's Web AppInfo for this test only.
        Services.AddSingleton(new AppInfo("0.1.0", AppChannel.Desktop, "Windows x64", @"C:\data\devtools.db"));
        var layout = RenderHome();
        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Settings));

        layout.Fire(c => c.FindAll("button").Single(b => b.TextContent.Contains("Open folder")), e => e.Click());

        Assert.Equal(1, Data.FolderOpens);
    }

    [Fact]
    public void Shortcut_help_lists_global_page_and_editor_shortcuts()
    {
        var layout = RenderShell<SampleToolPage>();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Shortcuts));

        var sections = layout.FindAll(".shortcuts section").ToDictionary(
            s => s.QuerySelector("h4")!.TextContent,
            s => s.QuerySelectorAll(".sc-row > span:first-child").Select(r => r.TextContent).ToList());
        Assert.Contains("Toggle sidebar", sections["Global"]);
        Assert.Contains("Go to tool 1 … 10", sections["Global"]); // Sample Tool, Daily Tracker, JSON Validator, JSON Viewer, JSON Minifier, JSON Normalizer, Base64, UUID Generator, Regex Checker, Diff Viewer (Alt+0)
        Assert.Equal(["Run the sample"], sections["Sample Tool"]);
        Assert.Contains("Duplicate line", sections["Code editor (GoLand keymap)"]);
    }

    [Fact]
    public void Key_bindings_cover_globals_jumps_and_the_current_page()
    {
        RenderShell<SampleToolPage>();

        var bindings = Services.GetRequiredService<ShellCommands>().Bindings();

        Assert.Contains(new KeyBinding("Mod+K", GlobalActions.Palette, Global: true, InTextFields: true), bindings);
        Assert.Contains(new KeyBinding("?", GlobalActions.Shortcuts, Global: true, InTextFields: false), bindings);
        Assert.Contains(new KeyBinding("Alt+1", "jump:sample", Global: true, InTextFields: true), bindings);
        Assert.Contains(new KeyBinding("Mod+J", "sample-run", Global: false, InTextFields: true), bindings);
    }

    [Fact]
    public void Running_a_bound_page_action_calls_its_handler()
    {
        var layout = RenderShell<SampleToolPage>();

        layout.InvokeAsync(() => layout.Instance.OnShortcut("sample-run"));

        Assert.Equal("Runs: 1", layout.Find("#runs").TextContent);
    }

    [Fact]
    public void Sidebar_toggle_collapses_to_the_rail_and_remembers_it()
    {
        var layout = RenderHome();

        layout.InvokeAsync(() => layout.Instance.OnShortcut(GlobalActions.Sidebar));

        Assert.Contains("is-collapsed", layout.Find(".app").ClassList);
        Assert.Equal(true, Settings.Values[SettingKeys.SidebarCollapsed]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Topbar_toggle_is_on_every_page_and_the_menu_button_is_gone(bool toolPage)
    {
        var layout = toolPage ? RenderShell<SampleToolPage>() : RenderHome();

        Assert.Single(layout.FindAll(".topbar #sidebar-toggle"));
        Assert.Empty(layout.FindAll(".menu-btn"));
    }

    [Fact]
    public void Topbar_toggle_collapses_and_expands_the_sidebar()
    {
        var home = RenderHome();
        var toggle = home.Find("#sidebar-toggle");
        Assert.Equal("Collapse sidebar", toggle.GetAttribute("aria-label"));
        Assert.Equal("true", toggle.GetAttribute("aria-expanded"));
        Assert.Equal("sidebar", toggle.GetAttribute("aria-controls"));
        Assert.Single(home.FindAll("aside#sidebar"));
        Assert.Equal("Collapse sidebar", home.Find(".tip-label").TextContent);

        toggle.Click();

        Assert.Contains("is-collapsed", home.Find(".app").ClassList);
        Assert.Equal(true, Settings.Values[SettingKeys.SidebarCollapsed]);
        Assert.Equal("Expand sidebar", home.Find("#sidebar-toggle").GetAttribute("aria-label"));
        Assert.Equal("false", home.Find("#sidebar-toggle").GetAttribute("aria-expanded"));
        Assert.Equal("Expand sidebar", home.Find(".tip-label").TextContent);

        home.Find("#sidebar-toggle").Click();

        Assert.DoesNotContain("is-collapsed", home.Find(".app").ClassList);
        Assert.Equal(false, Settings.Values[SettingKeys.SidebarCollapsed]);
    }

    [Fact]
    public void Topbar_toggle_opens_navigation_when_narrow()
    {
        var layout = RenderHome();

        layout.InvokeAsync(() => layout.Instance.OnNarrowChanged(true));

        var toggle = layout.Find("#sidebar-toggle");
        Assert.Equal("Open navigation", toggle.GetAttribute("aria-label"));
        Assert.Equal("false", toggle.GetAttribute("aria-expanded"));

        layout.InvokeAsync(() => Shell.SetNavOpen(true));

        Assert.Equal("true", layout.Find("#sidebar-toggle").GetAttribute("aria-expanded"));
        Assert.Contains("is-nav-open", layout.Find(".app").ClassList);
    }

    [Fact]
    public void Sidebar_head_has_no_toggle_and_the_drawer_close_button_closes_it()
    {
        var layout = RenderHome();
        layout.InvokeAsync(() => Shell.SetNavOpen(true));

        var head = layout.Find(".sidebar-head");
        Assert.Null(head.QuerySelector("[aria-label='Collapse sidebar']"));
        Assert.Single(head.QuerySelectorAll("button")); // only the drawer's ×

        layout.Find(".sidebar-head .drawer-close").Click();

        Assert.False(Shell.NavOpen);
        Assert.DoesNotContain("is-nav-open", layout.Find(".app").ClassList);
        // Focus goes back to the top bar toggle (shell.js does the focusing).
        Assert.Contains(ShellJs.Invocations, i => i.Identifier == "focusById" && (string?)i.Arguments[0] == "sidebar-toggle");
    }

    [Theory]
    [InlineData(KeyPlatform.Windows, "Ctrl+B", "Control+B")]
    [InlineData(KeyPlatform.Mac, "⌘B", "Meta+B")]
    public void Topbar_toggle_shows_the_shortcut_for_the_platform(KeyPlatform platform, string label, string ariaKeys)
    {
        Shell.Platform = platform;

        var layout = RenderHome();

        Assert.Equal(label, layout.Find(".tip-shortcut").TextContent);
        Assert.Equal(ariaKeys, layout.Find("#sidebar-toggle").GetAttribute("aria-keyshortcuts"));
    }

    [Fact]
    public void Key_labels_follow_the_platform()
    {
        Shell.Platform = KeyPlatform.Mac;

        var layout = RenderHome();

        Assert.Equal("⌘K", layout.Find(".sidebar-search .keys").TextContent);
    }

    [Fact]
    public void Toast_undo_runs_the_undo_and_confirms()
    {
        var layout = RenderHome();
        var undone = false;
        var toasts = Services.GetRequiredService<ToastService>();

        layout.InvokeAsync(() => toasts.Show("Deleted", undo: () => { undone = true; return Task.CompletedTask; }));
        layout.InvokeAsync(() => layout.Instance.OnShortcut(ShellCommands.ToastUndo));

        Assert.True(undone);
        Assert.Equal("Undone", layout.Find(".toast .grow").TextContent);
    }

    private static List<string> PaletteItems(IRenderedComponent<MainLayout> layout, string group)
    {
        // Walk the list in order: rows belong to the most recent group heading above them.
        var items = new List<string>();
        var current = "";
        foreach (var node in layout.Find(".palette-list").Children)
        {
            if (node.ClassList.Contains("palette-group"))
            {
                current = node.TextContent;
            }
            else if (current == group)
            {
                items.Add(node.QuerySelector(".label")!.TextContent);
            }
        }

        return items;
    }
}
