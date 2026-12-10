using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DevTools.Core.Mermaid;
using DevTools.Core.Storage;
using DevTools.UI.Tools.Mermaid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.9.0 spec's smoke path in a real browser with the real mermaid.js: Flowchart template → SVG; break line 2 →
/// error callout with the old SVG kept; fix → re-render; Ctrl+S → name → save → reload → in the drawer; export PNG 2x
/// and SVG and check the files.
/// </summary>
[Collection(AppCollection.Name)]
public class MermaidSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Template_error_fix_save_reload_and_export()
    {
        await ResetAsync();
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        await Expect(page.Locator("#mm-empty")).ToBeVisibleAsync();

        // Flowchart template: mermaid renders it into the stage.
        await page.Locator("#mm-empty .tpl-grid button", new() { HasText = "Flowchart" }).ClickAsync();
        var svg = page.Locator("#mm-stage svg");
        await Expect(svg).ToBeVisibleAsync();
        await Expect(page.Locator("#mm-status")).ToContainTextAsync("Rendered in");
        await Expect(page.Locator("#mm-stage svg foreignObject")).ToHaveCountAsync(0);

        // Break line 2 ("  A[Cart] --> B{Signed in?}") by deleting its "}": the callout points at it and the last good
        // diagram stays on screen, dimmed.
        await page.Locator("#mm-pane-source .monaco-editor .view-lines").ClickAsync();
        await page.Keyboard.PressAsync(PlatformKeys.DocumentStart);
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.PressAsync("Backspace");
        await Expect(page.Locator("#mm-error")).ToContainTextAsync("Parse error on line 2:");
        await Expect(page.Locator("#mm-badge")).ToHaveTextAsync("Showing previous preview");
        await Expect(svg).ToBeVisibleAsync();
        await Expect(page.Locator("#mm-canvas")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-stale"));

        // Fix it: rendered again.
        await page.Keyboard.TypeAsync("}");
        await Expect(page.Locator("#mm-error")).ToHaveCountAsync(0);
        await Expect(page.Locator("#mm-badge")).ToContainTextAsync("Rendered in");

        // Ctrl+S from the editor asks for a name the first time.
        await page.Keyboard.PressAsync("ControlOrMeta+s");
        var name = page.Locator("#mm-name-input");
        await Expect(name).ToBeFocusedAsync();
        await name.FillAsync("smoke-checkout");
        await name.PressAsync("Enter");
        await Expect(page.Locator("#mm-name")).ToHaveTextAsync("smoke-checkout.mmd");
        await Expect(page.Locator("#mm-dirty")).ToHaveCountAsync(0);

        // The row is in SQLite and the page remembers it is open: then reload.
        var repository = app.Services.GetRequiredService<IDiagramRepository>();
        var saved = (await repository.ListAsync(ct: TestContext.Current.CancellationToken)).Single(d => d.Name == "smoke-checkout");
        await app.WaitForToolStateAsync<MermaidUi>(MermaidPage.ToolId, MermaidPage.UiKey, ui => ui.CurrentDiagramId == saved.Id);
        await page.ReloadAsync();
        await OpenAsync(page);

        await Expect(page.Locator("#mm-restored")).ToContainTextAsync("Restored from last session");
        await Expect(page.Locator($"#mm-list .dg[data-id='{saved.Id}']")).ToContainTextAsync("smoke-checkout.mmd");
        await Expect(page.Locator("#mm-name")).ToHaveTextAsync("smoke-checkout.mmd");
        await Expect(svg).ToBeVisibleAsync();
        await Expect(page.Locator("#mm-status")).ToContainTextAsync("Rendered in");

        // Export PNG at 2x: the file is a PNG twice the size of the diagram.
        var width = Size(await svg.GetAttributeAsync("width"));
        var height = Size(await svg.GetAttributeAsync("height"));
        await page.Locator("#mm-export").ClickAsync();
        await page.Locator("#mm-exp-format [data-format='Png']").ClickAsync();
        await page.Locator("#mm-exp-scale [data-scale='2']").ClickAsync();
        await Expect(page.Locator("#mm-exp-go")).ToHaveTextAsync("Export PNG");
        var png = await DownloadAsync(page, "smoke-checkout@2x.png");
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        Assert.Equal((int)Math.Round(width * 2), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal((int)Math.Round(height * 2), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        await Expect(page.Locator(".toast").Last).ToContainTextAsync("Saved smoke-checkout@2x.png");

        // Export SVG: an XML declaration (spec: "XML header"), then the <svg> root, with no foreignObject.
        await page.Locator("#mm-export").ClickAsync();
        await page.Locator("#mm-exp-format [data-format='Svg']").ClickAsync();
        await Expect(page.Locator("#mm-exp-go")).ToHaveTextAsync("Export SVG");
        var file = Encoding.UTF8.GetString(await DownloadAsync(page, "smoke-checkout.svg"));
        var body = file.StartsWith("<?xml", StringComparison.Ordinal) ? file[(file.IndexOf("?>", StringComparison.Ordinal) + 2)..].TrimStart() : file;
        Assert.StartsWith("<svg", body, StringComparison.Ordinal);
        Assert.DoesNotContain("foreignObject", body, StringComparison.Ordinal);
    }

    private static double Size(string? attribute) => double.Parse(attribute!, CultureInfo.InvariantCulture);

    private static async Task<byte[]> DownloadAsync(IPage page, string expectedName)
    {
        var download = await page.RunAndWaitForDownloadAsync(() => page.Locator("#mm-exp-go").ClickAsync());
        Assert.Equal(expectedName, download.SuggestedFilename);
        var path = Path.Combine(Path.GetTempPath(), "devtools-e2e-" + Guid.NewGuid().ToString("N") + Path.GetExtension(expectedName));
        try
        {
            await download.SaveAsAsync(path);
            return await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Tests share one data folder: start from no saved diagrams and nothing open, so the empty state shows.
    private async Task ResetAsync()
    {
        var repository = app.Services.GetRequiredService<IDiagramRepository>();
        foreach (var diagram in await repository.ListAsync(ct: TestContext.Current.CancellationToken))
        {
            await repository.DeleteAsync(diagram.Id, TestContext.Current.CancellationToken);
        }

        var state = app.Services.GetRequiredService<IToolStateStore>();
        await state.DeleteAsync(MermaidPage.ToolId, MermaidPage.UiKey, TestContext.Current.CancellationToken);
        await state.DeleteAsync(MermaidPage.ToolId, MermaidPage.NewDraftKey, TestContext.Current.CancellationToken);
    }

    private static async Task OpenAsync(IPage page)
    {
        if (!page.Url.Contains("/tools/mermaid", StringComparison.Ordinal))
        {
            await AppFixture.OpenAsync(page, "/tools/mermaid");
        }
        else
        {
            await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        }

        await page.Locator("html[data-mermaid-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
    }
}
