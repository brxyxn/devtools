using DevTools.Core.RegexChecker;
using DevTools.UI.Tools.RegexChecker;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.6.0 spec's smoke path in a real browser: load sample → 5 matches; F3 moves the selection; a catastrophic
/// pattern times out while the editor keeps accepting typing; reload restores.
/// </summary>
[Collection(AppCollection.Name)]
public class RegexSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Sample_matches_F3_moves_and_a_catastrophic_pattern_times_out_without_blocking_typing()
    {
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's pattern and text; clear them first.
        if (await page.Locator("#rx-load-sample").CountAsync() == 0)
        {
            await page.Locator("#rx-clear").ClickAsync();
        }

        await page.Locator("#rx-load-sample").ClickAsync();
        await Expect(page.Locator("#rx-badge")).ToHaveTextAsync("5 matches");
        await Expect(page.Locator(".rx-table tbody tr")).ToHaveCountAsync(5);
        await Expect(page.Locator("#rx-position")).ToHaveTextAsync("1 / 5");
        await Expect(page.Locator(".rx-text-code .rx-m1").First).ToBeAttachedAsync(); // highlighted in Monaco

        // F3 works with the caret in the test-text editor (it overrides Monaco's find-next here).
        await FocusTextAsync(page);
        await page.Keyboard.PressAsync("F3");
        await page.Keyboard.PressAsync("F3");
        await page.Keyboard.PressAsync("F3");
        await Expect(page.Locator("#rx-position")).ToHaveTextAsync("4 / 5");
        await Expect(page.Locator(".rx-table tbody tr.is-sel td").Nth(1)).ToHaveTextAsync("PAY-1423");

        // Alt+I toggles IgnoreCase without typing anything into the editor.
        await page.Keyboard.PressAsync("Alt+KeyI");
        await Expect(page.Locator("#rx-flag-IgnoreCase")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(page.Locator("#rx-options")).ToHaveTextAsync("RegexOptions.IgnoreCase");
        await page.Keyboard.PressAsync("Alt+KeyI");
        await Expect(page.Locator("#rx-options")).ToHaveTextAsync("RegexOptions.None");

        // A catastrophic pattern on 52 a's and a '!'.
        await page.Keyboard.PressAsync("Alt+KeyP");
        // The shortcut is handled on the server, which then focuses the editor: wait for that before typing.
        await Expect(page.Locator(".rx-pattern-code .monaco-editor.focused")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+a");
        await page.Keyboard.InsertTextAsync(RegexSamples.CatastrophicPattern);
        await FocusTextAsync(page);
        await page.Keyboard.PressAsync("ControlOrMeta+a");
        await page.Keyboard.InsertTextAsync(RegexSamples.CatastrophicText);

        await Expect(page.Locator("#rx-timeout-callout .callout-title"))
            .ToHaveTextAsync("Match timed out after 250 ms — catastrophic backtracking likely in (a+)+");
        await Expect(page.Locator("#rx-badge")).ToHaveTextAsync("timed out");

        // The guard kept the circuit free: the editor still takes typing and the page still answers.
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.InsertTextAsync("?");
        await Expect(page.Locator("#rx-stats")).ToHaveTextAsync("1 line · 54 chars");

        await page.Locator("#rx-fix-atomic").ClickAsync();
        await Expect(page.Locator("#rx-badge")).ToHaveTextAsync("0 matches");

        // Saves are debounced (500 ms) and then written to SQLite: wait for the last change, then reload.
        await app.WaitForToolStateAsync<RegexSavedState>(RegexCheckerPage.ToolId, "state", s => s.Pattern == "^(?>a+)+$");
        await app.WaitForToolStateAsync<RegexSavedText>(RegexCheckerPage.ToolId, "text", t => t.Text.EndsWith("!?", StringComparison.Ordinal));
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-regex-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#rx-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#rx-badge")).ToHaveTextAsync("0 matches");
        await Expect(page.Locator(".rx-pattern-code .view-lines")).ToHaveTextAsync("^(?>a+)+$");
    }

    // Past the line-number gutter, so the click lands in the text even when it is scrolled sideways.
    private static Task FocusTextAsync(IPage page) =>
        page.Locator(".rx-text-code .monaco-editor").ClickAsync(new() { Position = new() { X = 120, Y = 8 } });

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/regex");
        await page.Locator("html[data-regex-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".rx-pattern-code .monaco-editor").WaitForAsync();
    }
}
