using DevTools.Core.Base64;
using DevTools.UI.Tools.Base64;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.4.0 spec's smoke path in a real browser: drop a PDF → it is encoded → Use output as input → the PDF is
/// recognised and downloads with its name → a broken input shows the error → reload restores it.
/// </summary>
[Collection(AppCollection.Name)]
public class Base64SmokeTests(AppFixture app)
{
    [Fact]
    public async Task A_dropped_pdf_is_encoded_decoded_again_downloaded_and_an_error_is_explained()
    {
        var page = await app.NewPageAsync();
        // Every download the page starts. Only the click on Download may start one: in a browser without a PDF viewer
        // (headless Chromium) the PDF preview's frame used to download the PDF too, named after the blob's GUID, and
        // when that landed after RunAndWaitForDownloadAsync subscribed the test got the wrong file.
        var downloads = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Download += (_, d) => downloads.Enqueue(d.SuggestedFilename);
        await OpenAsync(page);
        // Tests share one data folder, so the page may open with an earlier run's input; clear it first.
        await page.Locator("#b64-clear").ClickAsync();
        await Expect(page.Locator(".b64-page")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-empty"));

        // Drop the sample PDF anywhere on the page. The file is built inside the browser from its Base64, and the drop
        // event carries a real DataTransfer, as a drag from the desktop would.
        var transfer = await page.EvaluateHandleAsync(
            """
            base64 => {
              const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
              const transfer = new DataTransfer();
              transfer.items.add(new File([bytes], 'sample-invoice.pdf', { type: 'application/pdf' }));
              return transfer;
            }
            """, Convert.ToBase64String(Base64Samples.InvoicePdf));
        await page.DispatchEventAsync(".b64-page", "drop", new { dataTransfer = transfer });

        await Expect(page.Locator("#b64-input-title")).ToHaveTextAsync("Input · File");
        await Expect(page.Locator("#b64-file-name-in")).ToHaveTextAsync("sample-invoice.pdf");
        await Expect(page.Locator(".b64-output-code .view-lines")).ToContainTextAsync("JVBERi0xLjcK"); // "%PDF-1.7\n"
        await Expect(page.Locator("#b64-roundtrip")).ToHaveTextAsync("Round-trip check ✓");
        await Expect(page.Locator("#b64-status")).ToContainTextAsync("Encoded in");

        // Use output as input (the shortcut fires from anywhere on the page).
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+S");

        await Expect(page.Locator("#b64-type")).ToHaveTextAsync("PDF · 2 pages");
        await Expect(page.Locator("#b64-mode button.is-on")).ToHaveTextAsync("Decode");
        await Expect(page.Locator("#b64-badge")).ToHaveTextAsync("Valid Base64");
        await Expect(page.Locator("#b64-file-name")).ToHaveValueAsync("sample-invoice");
        await Expect(page.Locator("#b64-ext")).ToHaveTextAsync(".pdf");

        var download = await page.RunAndWaitForDownloadAsync(() => page.Locator("#b64-download").ClickAsync());
        Assert.Equal("sample-invoice.pdf", download.SuggestedFilename);
        var saved = Path.Combine(Path.GetTempPath(), "devtools-e2e-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await download.SaveAsAsync(saved);
            Assert.Equal(Base64Samples.InvoicePdf, await File.ReadAllBytesAsync(saved, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(saved);
        }

        // The mockup's error text, typed into the empty page. It is not valid Base64, so the page would pick Encode by
        // itself; choosing Decode first is kept (the user's choice is never overridden).
        await page.Locator("#b64-clear").ClickAsync();
        await Expect(page.Locator(".b64-page")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-empty"));
        await page.Locator("#b64-mode button", new() { HasText = "Decode" }).ClickAsync();
        await Expect(page.Locator("#b64-mode button.is-on")).ToHaveTextAsync("Decode");
        var lines = Base64Samples.ErrorExample.Split('\n');
        await page.Locator(".b64-input-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.InsertTextAsync(lines[0]);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.InsertTextAsync(lines[1]);

        await Expect(page.Locator("#b64-callout .callout-title")).ToHaveTextAsync("Can’t decode: invalid character at line 2, column 21");
        await Expect(page.Locator("#b64-badge")).ToHaveTextAsync("Invalid at Ln 2, Col 21");
        await Expect(page.Locator("#b64-status")).ToHaveTextAsync("✕ 1 error");

        // Saves are debounced (500 ms) and then written to SQLite: wait until the input is stored, then reload.
        // Monaco types CRLF on Windows.
        await app.WaitForToolStateAsync<Base64Input>(Base64Page.ToolId, "input", input => input.Text.ReplaceLineEndings("\n") == Base64Samples.ErrorExample);
        await app.WaitForToolStateAsync<Base64Options>(Base64Page.ToolId, "options", options => options.Mode == "decode");
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-base64-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#b64-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator("#b64-callout .callout-title")).ToHaveTextAsync("Can’t decode: invalid character at line 2, column 21");

        await page.Locator("#b64-ignore").ClickAsync();
        await Expect(page.Locator("#b64-ignored")).ToHaveTextAsync("1 character ignored");
        Assert.Equal(["sample-invoice.pdf"], downloads);
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/base64");
        await page.Locator("html[data-base64-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".b64-input-code .monaco-editor").WaitForAsync();
    }
}
