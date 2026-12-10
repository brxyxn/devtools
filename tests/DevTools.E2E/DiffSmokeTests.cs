using DevTools.Core.Diff;
using DevTools.UI.Tools.DiffViewer;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.8.0 spec's smoke path in a real browser: two files dropped together fill both sides; F7 twice moves to
/// change 3; Ctrl+Shift+→ applies it to the right side and Ctrl+Z there restores it; reload restores the comparison.
/// </summary>
[Collection(AppCollection.Name)]
public class DiffSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Dropped_files_F7_apply_and_undo_then_reload_restores()
    {
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's comparison; clear it first.
        if (await page.Locator("#df-empty").CountAsync() == 0)
        {
            await page.Locator("#df-clear").ClickAsync();
        }

        await Expect(page.Locator("#df-empty")).ToBeVisibleAsync();

        // Drop both files at once. They are built inside the browser, and the drop event carries a real DataTransfer,
        // as a drag from the desktop would: the first file goes left, the second right.
        var transfer = await page.EvaluateHandleAsync(
            """
            ([left, right]) => {
              const transfer = new DataTransfer();
              transfer.items.add(new File([left], 'appsettings.json', { type: 'application/json' }));
              transfer.items.add(new File([right], 'appsettings.Staging.json', { type: 'application/json' }));
              return transfer;
            }
            """, new[] { DiffSamples.Left, DiffSamples.Right });
        await page.DispatchEventAsync(".df-page", "drop", new { dataTransfer = transfer });

        await Expect(page.Locator("#df-head-left .name")).ToHaveTextAsync("appsettings.json");
        await Expect(page.Locator("#df-head-right .name")).ToHaveTextAsync("appsettings.Staging.json");
        await Expect(page.Locator("#df-pos")).ToHaveTextAsync("Change 1 of 3");
        await Expect(page.Locator("#df-stats")).ToHaveTextAsync("+4−1~4");
        // Monaco shows the .NET diff: the removed UseLegacyTax line is coloured on the left.
        await Expect(page.Locator(".df-editor .editor.original .dt-diff-del").First).ToBeAttachedAsync();

        // F7 works with the caret in the right editor (it replaces Monaco's own F7 there).
        await FocusRightAsync(page);
        await page.Keyboard.PressAsync("F7");
        await page.Keyboard.PressAsync("F7");
        await Expect(page.Locator("#df-pos")).ToHaveTextAsync("Change 3 of 3");

        // Apply change 3 (the Checkout block) to the right side: the right side now matches there.
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+ArrowRight");
        await Expect(page.Locator("#df-stats")).ToHaveTextAsync("+0−0~2");
        await Expect(page.Locator("#df-pos")).ToHaveTextAsync("Change 2 of 2");
        await Expect(page.Locator("#df-edited-right")).ToBeVisibleAsync();

        // The apply focused the right editor and was one edit there: Ctrl+Z restores it.
        await Expect(page.Locator(".df-editor .editor.modified .monaco-editor.focused")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+z");
        await Expect(page.Locator("#df-stats")).ToHaveTextAsync("+4−1~4");
        await Expect(page.Locator("#df-edited-right")).ToHaveCountAsync(0);

        // Saves are debounced (500 ms) and then written to SQLite: wait for the last change, then reload.
        await app.WaitForToolStateAsync<string>(DiffViewerPage.ToolId, "right", r => r == DiffSamples.Right);
        await app.WaitForToolStateAsync<string>(DiffViewerPage.ToolId, "rightName", n => n == "appsettings.Staging.json");
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-diff-viewer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#df-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#df-pos")).ToHaveTextAsync("Change 1 of 3");
        await Expect(page.Locator("#df-head-left .name")).ToHaveTextAsync("appsettings.json");
    }

    // Past the line-number and » / « gutters, so the click lands in the text.
    private static Task FocusRightAsync(IPage page) =>
        page.Locator(".df-editor .editor.modified .monaco-editor").ClickAsync(new() { Position = new() { X = 160, Y = 8 } });

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/diff");
        await page.Locator("html[data-diff-viewer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".df-editor .monaco-diff-editor").WaitForAsync();
    }
}
