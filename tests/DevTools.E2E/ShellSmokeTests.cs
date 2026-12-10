using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>The v0.1.0 smoke test that was never written: palette navigation, theme, Settings, update check.</summary>
[Collection(AppCollection.Name)]
public class ShellSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Palette_theme_settings_and_update_check_work_in_a_real_browser()
    {
        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker");
        await Expect(page.Locator(".topbar h1")).ToHaveTextAsync("Daily Tracker");

        // Mod+K → "home" → Enter. Control on Windows/Linux; the app maps Mod to Cmd only on macOS.
        await page.Keyboard.PressAsync(OperatingSystem.IsMacOS() ? "Meta+k" : "Control+k");
        await Expect(page.Locator("#palette-q")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("home");
        await Expect(page.Locator("#palette-list [aria-selected=true]")).ToContainTextAsync("Home");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".topbar h1")).ToHaveTextAsync("Home");

        // Toggle theme: dark is the default.
        var html = page.Locator("html");
        var before = await html.GetAttributeAsync("data-theme");
        await page.GetByRole(AriaRole.Button, new() { Name = "Toggle theme" }).ClickAsync();
        await Expect(html).Not.ToHaveAttributeAsync("data-theme", before ?? "");

        // Settings → Check for updates, answered by the fake release feed.
        await page.GetByRole(AriaRole.Button, new() { Name = "Settings" }).First.ClickAsync();
        await page.Locator("#check-updates").ClickAsync();
        await Expect(page.Locator("#update-status")).ToContainTextAsync("9.9.9");
    }
}
