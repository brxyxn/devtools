using DevTools.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>v1.13.0: one sidebar toggle in the top bar, for wide and narrow windows.</summary>
[Collection(AppCollection.Name)]
public class SidebarToggleTests(AppFixture app)
{
    [Fact]
    public async Task Wide_toggle_collapses_to_the_rail_and_back_and_is_saved()
    {
        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/");
        var toggle = page.Locator("#sidebar-toggle");
        var sidebar = page.Locator(".sidebar");
        var settings = app.Services.GetRequiredService<ISettingsStore>();

        await Expect(page.Locator(".menu-btn")).ToHaveCountAsync(0);
        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Collapse sidebar");

        await toggle.ClickAsync();

        await Expect(page.Locator(".app")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bis-collapsed\b"));
        await Expect(toggle).ToBeVisibleAsync();
        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Expand sidebar");
        Assert.Equal(52, (await sidebar.BoundingBoxAsync())!.Width);
        Assert.True(await SavedSidebarCollapsedAsync(settings, expected: true));

        // Back with the mouse, without knowing the shortcut (the acceptance criterion this version exists for).
        await toggle.ClickAsync();

        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Collapse sidebar");
        Assert.Equal(228, (await sidebar.BoundingBoxAsync())!.Width);
        Assert.False(await SavedSidebarCollapsedAsync(settings, expected: false));

        // Ctrl+B still works, both ways. Control on Windows/Linux; the app maps Mod to Cmd only on macOS.
        var modB = OperatingSystem.IsMacOS() ? "Meta+b" : "Control+b";
        await page.Keyboard.PressAsync(modB);
        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Expand sidebar");
        await page.Keyboard.PressAsync(modB);
        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Collapse sidebar");
    }

    // The toggle re-renders first and saves the setting after (ShellCommands.ToggleSidebarAsync), so the page can show
    // the new state while the SQLite write is still running. Poll the store, like Playwright's Expect polls the page,
    // instead of reading it once: a single read failed on slow CI runners (the v1.13.0 and v1.15.1 release runs).
    private static async Task<bool> SavedSidebarCollapsedAsync(ISettingsStore settings, bool expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var saved = await settings.GetAsync(SettingKeys.SidebarCollapsed, !expected, ct);
        while (saved != expected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, ct);
            saved = await settings.GetAsync(SettingKeys.SidebarCollapsed, !expected, ct);
        }

        return saved;
    }

    [Fact]
    public async Task Narrow_toggle_opens_the_drawer_and_close_returns_focus()
    {
        var page = await app.NewPageAsync();
        await page.SetViewportSizeAsync(768, 900);
        await AppFixture.OpenAsync(page, "/");
        var toggle = page.Locator("#sidebar-toggle");
        var shell = page.Locator(".app");
        var open = new System.Text.RegularExpressions.Regex(@"\bis-nav-open\b");

        await Expect(toggle).ToHaveAttributeAsync("aria-label", "Open navigation");
        await Expect(page.Locator(".menu-btn")).ToHaveCountAsync(0);

        // × closes it and gives focus back to the top bar button.
        await toggle.ClickAsync();
        await Expect(shell).ToHaveClassAsync(open);
        await Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");
        await page.GetByRole(AriaRole.Button, new() { Name = "Close navigation" }).ClickAsync();
        await Expect(shell).Not.ToHaveClassAsync(open);
        await Expect(toggle).ToBeFocusedAsync();
        await Expect(toggle).ToHaveAttributeAsync("aria-expanded", "false");

        // Esc closes it.
        await toggle.ClickAsync();
        await Expect(shell).ToHaveClassAsync(open);
        await page.Keyboard.PressAsync("Escape");
        await Expect(shell).Not.ToHaveClassAsync(open);
        await Expect(toggle).ToBeFocusedAsync();

        // So does a click on the scrim, right of the 280 px drawer.
        await toggle.ClickAsync();
        await Expect(shell).ToHaveClassAsync(open);
        await page.Locator(".sidebar-scrim").ClickAsync(new() { Position = new() { X = 600, Y = 400 } });
        await Expect(shell).Not.ToHaveClassAsync(open);
        await Expect(toggle).ToBeFocusedAsync();
    }
}
