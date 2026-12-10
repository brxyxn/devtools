using System.Text.RegularExpressions;
using DevTools.Core.JsonNormalizer;
using DevTools.UI.Tools.JsonNormalizer;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.3.0 spec's smoke path in a real browser: sample → camelCase → acronyms preserved → broken input keeps the last
/// valid output → Output → input and Undo → reload restores the options.
/// </summary>
[Collection(AppCollection.Name)]
public class JsonNormalizerSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Sample_is_renamed_switched_broken_swapped_and_restored()
    {
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's input; clear it first.
        await page.Locator("#jn-clear").ClickAsync();
        await page.Locator(".jn-empty button", new() { HasText = "Load sample" }).ClickAsync();

        await Expect(page.Locator("#jn-renamed")).ToHaveTextAsync("38 keys renamed");
        await Expect(page.Locator("#jn-status-collisions")).ToContainTextAsync("1 collision");
        await Expect(page.Locator("#jn-collision-title")).ToHaveTextAsync("1 key collision at $.Users[0].profile");
        var output = page.Locator(".jn-output-code .view-lines");
        await Expect(output).ToContainTextAsync("\"request_id\"");
        await Expect(page.Locator(".jn-output-code .dt-renamed").First).ToBeVisibleAsync();

        await page.Locator("#jn-case button", new() { HasText = "camelCase" }).ClickAsync();
        await Expect(output).ToContainTextAsync("\"requestId\"");
        await Expect(page.Locator("#jn-out-name")).ToHaveTextAsync("users-export.camel.json");

        await page.Locator("#jn-acronyms").ClickAsync();
        await page.Locator(".combo-option", new() { HasText = "Preserve" }).ClickAsync();
        await Expect(output).ToContainTextAsync("\"requestID\"");

        // Break the input: text after the root value.
        await page.Locator(".jn-input-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.PressAsync(PlatformKeys.DocumentEnd);
        await page.Keyboard.InsertTextAsync(" x");
        await Expect(page.Locator("#jn-stale")).ToHaveTextAsync("Last valid output");
        await Expect(page.Locator("#jn-error")).ToContainTextAsync("Input is not valid JSON");
        await Expect(output).ToContainTextAsync("\"requestID\"");
        await page.Keyboard.PressAsync("Backspace");
        await page.Keyboard.PressAsync("Backspace");
        await Expect(page.Locator("#jn-stale")).ToHaveCountAsync(0);

        // Output → input, then Undo from the toast. Monaco draws only the lines in view, and the caret is at the end,
        // so check keys near the bottom.
        var input = page.Locator(".jn-input-code .view-lines");
        await page.Locator("#jn-swap").ClickAsync();
        await Expect(page.Locator("#jn-file-name")).ToHaveTextAsync("users-export.camel.json");
        await Expect(input).ToContainTextAsync("\"ipAllowList\"");
        await page.Locator(".toast", new() { HasText = "Output moved to input" }).GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(page.Locator("#jn-file-name")).ToHaveTextAsync("users-export.json");
        await Expect(input).ToContainTextAsync("\"IPAllowList\"");

        // Saves are debounced (500 ms) and then written to SQLite: wait until the last change is stored, then reload.
        await app.WaitForToolStateAsync<NormalizerInput>(JsonNormalizerPage.ToolId, "input", input => input.Text.Contains("\"IPAllowList\"", StringComparison.Ordinal));
        await app.WaitForToolStateAsync<NormalizerOptions>(JsonNormalizerPage.ToolId, "options", options => options is { Case: "camel", Acronyms: "preserve" });
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-json-normalizer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#jn-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#jn-case button", new() { HasText = "camelCase" })).ToHaveClassAsync(new Regex("is-on"));
        await Expect(page.Locator("#jn-options-saved")).ToHaveTextAsync("Options saved · camelCase · recursive · acronyms preserved");
        await Expect(output).ToContainTextAsync("\"requestID\"");
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/json-normalizer");
        await page.Locator("html[data-json-normalizer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".jn-input-code .monaco-editor").WaitForAsync();
    }
}
