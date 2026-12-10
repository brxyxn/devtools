using DevTools.Core.Uuid;
using DevTools.UI.Tools.Uuid;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.5.0 spec's smoke path in a real browser: generate 100 v7 → Copy all → the clipboard has 100 ascending
/// lines → decode the first → its timestamp is now → reload → the same list and options are back.
/// </summary>
[Collection(AppCollection.Name)]
public class UuidSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Generate_copy_decode_and_restore_100_v7()
    {
        var page = await app.NewPageAsync();
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = app.BaseUrl });
        await OpenAsync(page);

        // Tests share one data folder, so start from known options: v7, lower case, hyphens, no wrap, new lines.
        await page.Locator("#uu-version button", new() { HasText = "v7" }).ClickAsync();
        await page.Locator("#uu-case button", new() { HasText = "lowercase" }).ClickAsync();
        await page.Locator("#uu-wrap button", new() { HasText = "none" }).ClickAsync();
        if (!await page.Locator("#uu-hyphens").IsCheckedAsync())
        {
            await page.Locator("#uu-hyphens").CheckAsync();
        }

        await page.Locator("#uu-count").FillAsync("100");
        await page.Locator("#uu-count").PressAsync("Tab"); // commits the count: regenerates
        var started = DateTimeOffset.UtcNow;
        await page.Keyboard.PressAsync("ControlOrMeta+Enter");

        await Expect(page.Locator(".toast").Filter(new() { HasText = "Generated 100 UUIDs" })).ToBeVisibleAsync();
        await Expect(page.Locator("#uu-list-title")).ToHaveTextAsync("100 × v7");
        await Expect(page.Locator("#uu-status")).ToHaveTextAsync("100 generated · v7 · sorted by time");

        await page.Locator("#uu-copy-all").ClickAsync();
        await Expect(page.Locator(".toast").Filter(new() { HasText = "Copied 100 UUIDs (one per line)" })).ToBeVisibleAsync();
        var copied = await page.EvaluateAsync<string>("navigator.clipboard.readText()");
        // The page writes "\n"; the Windows clipboard hands text back with "\r\n".
        var lines = copied.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal(100, lines.Length);
        Assert.Equal(lines.Order(StringComparer.Ordinal), lines); // ascending
        Assert.All(lines, l => Assert.Equal('7', l[14]));

        // Paste the first into Decode: its timestamp is the moment it was generated.
        await page.Locator("#uu-decode").FillAsync(lines[0]);
        await Expect(page.Locator("#uu-version-badge")).ToHaveTextAsync("Version 7 · Unix time + random");
        var unix = (await page.Locator("#uu-unix").TextContentAsync())!.Split(' ')[0];
        var created = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(unix, System.Globalization.CultureInfo.InvariantCulture));
        Assert.InRange(created, started.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));

        // Saves are debounced (500 ms) and then written to SQLite: wait until all three are stored, then reload.
        await app.WaitForToolStateAsync<string[]>(UuidPage.ToolId, "list", list => list.SequenceEqual(lines));
        await app.WaitForToolStateAsync<UuidOptions>(UuidPage.ToolId, "options", options => options.Count == 100 && options.Version == "v7");
        await app.WaitForToolStateAsync<string>(UuidPage.ToolId, "decodeInput", input => input == lines[0]);
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-uuid-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#uu-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#uu-list-title")).ToHaveTextAsync("100 × v7");
        await Expect(page.Locator("#uu-count")).ToHaveValueAsync("100");
        await Expect(page.Locator("#uu-list .uu-row .v").First).ToHaveTextAsync(lines[0]);
        await Expect(page.Locator("#uu-decode")).ToHaveValueAsync(lines[0]);
        await Expect(page.Locator("#uu-version-badge")).ToHaveTextAsync("Version 7 · Unix time + random");
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/uuid");
        await page.Locator("html[data-uuid-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
    }
}
