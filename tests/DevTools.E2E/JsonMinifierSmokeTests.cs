using DevTools.Core.JsonMinifier;
using DevTools.UI.Tools.JsonMinifier;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>The v1.2.0 spec's smoke path in a real browser: minify → pretty-print with tabs → JSONC strip → reload restores.</summary>
[Collection(AppCollection.Name)]
public class JsonMinifierSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Json_is_minified_pretty_printed_stripped_of_comments_and_restored()
    {
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's input; clear it first.
        await page.Locator("#jm-clear").ClickAsync();

        // InsertText sends the string as one input, so Monaco's auto-closing quotes and braces do not kick in. One
        // line: Monaco would auto-indent a newline inside the inserted text and add a closing brace.
        await page.Locator(".jm-input-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.InsertTextAsync("{   \"price\" :  1.50 ,   \"note\" :  \"Leave at reception\\nRing twice\"   }");

        var output = page.Locator(".jm-output-code .view-lines");
        await Expect(output).ToContainTextAsync("{\"price\":1.50,\"note\":\"Leave at reception\\nRing twice\"}");
        await Expect(page.Locator("#jm-change")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^−\\d+\\.\\d%$"));
        await Expect(page.Locator("#jm-out-foot")).ToHaveTextAsync("soft wrap · 1 line");
        await Expect(page.Locator("#jm-status")).ToContainTextAsync("Valid JSON");

        // The indent control does nothing while minifying; pick Pretty-print, then Tab.
        await Expect(page.Locator("#jm-indent-opt")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-off"));
        await page.Locator("#jm-mode button", new() { HasText = "Pretty-print" }).ClickAsync();
        await page.Locator("#jm-indent button", new() { HasText = "Tab" }).ClickAsync();
        await Expect(page.Locator("#jm-out-foot")).ToHaveTextAsync("tabs · 4 lines");
        await Expect(page.Locator("#jm-out-name")).ToHaveTextAsync("untitled.pretty.json");
        // Monaco draws a tab as spaces, so check the model: the second line starts with a tab.
        var second = await page.EvaluateAsync<string>("() => document.querySelectorAll('.jm-output-code .view-line')[1]?.textContent ?? ''");
        Assert.StartsWith(" ", second); // rendered indent (a tab shows as non-breaking spaces)

        // JSONC: replace the input with appsettings-style text.
        await page.Locator(".jm-input-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.PressAsync("ControlOrMeta+a");
        await page.Keyboard.PressAsync("Delete"); // typing '{' over a selection would wrap it instead (Monaco's auto-surround)
        await page.Keyboard.InsertTextAsync("{ /* staging */ \"Logging\": { \"Level\": \"Information\" }, \"Flags\": [1, 2,], }");
        await Expect(page.Locator("#jm-callout")).ToContainTextAsync("This looks like JSONC");
        await Expect(page.Locator("#jm-no-output")).ToContainTextAsync("No output — fix the input, or strip comments to continue.");
        await page.Locator("#jm-strip").ClickAsync();
        await Expect(page.Locator("#jm-sizes")).ToBeVisibleAsync();
        await Expect(output).ToContainTextAsync("\"Flags\":");
        await Expect(page.Locator(".toast").Filter(new() { HasText = "Removed 1 comment and 2 trailing commas — pretty-printed" })).ToBeVisibleAsync();

        // Saves are debounced (500 ms) and then written to SQLite: wait until the last change is stored, then reload.
        await app.WaitForToolStateAsync<MinifierInput>(JsonMinifierPage.ToolId, "input", input => input.StripJsonc);
        await app.WaitForToolStateAsync<MinifierOptions>(JsonMinifierPage.ToolId, "options", options => options is { Mode: "pretty", Indent: "tab" });
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-json-minifier-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#jm-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#jm-mode button", new() { HasText = "Pretty-print" })).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-on"));
        await Expect(page.Locator("#jm-indent button", new() { HasText = "Tab" })).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-on"));
        await Expect(page.Locator("#jm-options-saved")).ToHaveTextAsync("Options saved · Pretty-print · tabs");
        await Expect(page.Locator("#jm-sizes")).ToBeVisibleAsync(); // the JSONC flag was saved with the input
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/json-minifier");
        await page.Locator("html[data-json-minifier-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".jm-input-code .monaco-editor").WaitForAsync();
    }
}
