using DevTools.Core.JsonViewer;
using DevTools.UI.Tools.JsonViewer;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.7.0 spec's smoke path in a real browser: load sample → tree and Read-only badge; search "email" → count,
/// F3 opens the next match; Copy path in JS format → clipboard; Raw view, break the JSON → error callout, fix → tree
/// back; reload → selection and expanded nodes restored.
/// </summary>
[Collection(AppCollection.Name)]
public class JsonViewerSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Sample_search_copy_path_raw_error_and_restore()
    {
        var page = await app.NewPageAsync();
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = app.BaseUrl });
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's document; clear it first.
        if (await page.Locator("#vw-load-sample").CountAsync() == 0)
        {
            await page.Locator("#vw-clear").ClickAsync();
        }

        await page.Locator("#vw-load-sample").ClickAsync();
        await Expect(page.Locator(".vw-tree")).ToBeVisibleAsync();
        await Expect(page.Locator("#vw-readonly")).ToContainTextAsync("Read-only");
        await Expect(page.Locator("#vw-tree-name")).ToHaveTextAsync(ViewerSamples.FileName);

        // Search: the first match is selected, F3 moves to the next one and opens its (collapsed) parents.
        await page.Locator("#vw-q").FillAsync("email");
        await Expect(page.Locator("#vw-match-count")).ToHaveTextAsync("1 of 249");
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("$.orders[0].customer.email");
        await page.Keyboard.PressAsync("F3");
        await Expect(page.Locator("#vw-match-count")).ToHaveTextAsync("2 of 249");
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("$.orders[1].customer.email");
        await Expect(page.Locator(".vw-row.is-sel .vw-k")).ToHaveTextAsync("email");
        await page.Keyboard.PressAsync("Shift+F3");
        await Expect(page.Locator("#vw-match-count")).ToHaveTextAsync("1 of 249");

        // Copy path in JS format.
        await page.Locator("#vw-path-fmt").GetByRole(AriaRole.Button, new() { Name = "JS", Exact = true }).ClickAsync();
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("data.orders[0].customer.email");
        await page.Locator("#vw-copy-path").ClickAsync();
        await Expect(page.Locator(".toast").Last).ToContainTextAsync("Copied path: data.orders[0].customer.email");
        Assert.Equal("data.orders[0].customer.email", await page.EvaluateAsync<string>("navigator.clipboard.readText()"));

        // Raw view: break the JSON, then fix it.
        await page.Locator("#vw-view-seg").GetByRole(AriaRole.Tab, new() { Name = "Raw" }).ClickAsync();
        await Expect(page.Locator(".vw-raw .monaco-editor.focused")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync(PlatformKeys.DocumentEnd);
        await page.Keyboard.InsertTextAsync("x");
        await Expect(page.Locator("#vw-error .callout-title")).ToContainTextAsync("Can’t build the tree: unexpected content after the root value");
        await Expect(page.Locator("#vw-status")).ToContainTextAsync("Invalid JSON at");
        await page.Keyboard.PressAsync("Backspace");
        await Expect(page.Locator("#vw-error")).ToHaveCountAsync(0);
        await Expect(page.Locator("#vw-status")).ToContainTextAsync("Parsed in");

        // Back to the tree (the caret was at the end, so the root is selected); F3 goes to the first match again.
        await page.Locator("#vw-view-seg").GetByRole(AriaRole.Tab, new() { Name = "Tree" }).ClickAsync();
        await Expect(page.Locator(".vw-tree")).ToBeVisibleAsync();
        // Wait for the root to be selected before F3: pressing it earlier moves on from the previous match instead
        // (the flaky run in v1.8.0's full test pass ended on orders[1]).
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("data");
        await page.Keyboard.PressAsync("F3");
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("data.orders[0].customer.email");

        // Saves are debounced (500 ms) and then written to SQLite: wait for them, then reload.
        await app.WaitForToolStateAsync<ViewerTreeState>(JsonViewerPage.ToolId, "treeState",
            s => s.Selected == "$.orders[0].customer.email" && s.Expanded.Contains("$.orders[0].customer"));
        await app.WaitForToolStateAsync<ViewerView>(JsonViewerPage.ToolId, "view", v => v is { Mode: "tree", PathFormat: "js" });
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-json-viewer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#vw-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#vw-path")).ToHaveTextAsync("data.orders[0].customer.email");
        await Expect(page.Locator(".vw-row.is-sel .vw-k")).ToHaveTextAsync("email");
        await Expect(page.Locator(".vw-row[aria-level='4']", new() { HasText = "customer" }).First).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(page.Locator("#vw-q")).ToHaveValueAsync("email");
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/json-viewer");
        await page.Locator("html[data-json-viewer-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
    }
}
