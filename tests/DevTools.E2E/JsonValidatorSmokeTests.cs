using DevTools.Core.Storage;
using DevTools.UI.Tools.JsonValidator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>The v1.1.0 spec's smoke path in a real browser: type → error → fix → schema → reload restores.</summary>
[Collection(AppCollection.Name)]
public class JsonValidatorSmokeTests(AppFixture app)
{
    [Fact]
    public async Task Typed_json_is_checked_fixed_validated_against_a_schema_and_restored()
    {
        // Tests share one data folder: without this the page could open with an earlier test's input or schema (the
        // v1.15.1 runs typed in front of both and got the error at 14:5, then an invalid schema).
        await app.ResetToolStateAsync(JsonValidatorPage.ToolId);
        var page = await app.NewPageAsync();
        await OpenAsync(page);

        // The empty-state card covers the middle of the editor, so click the first line at its top-left.
        // InsertText sends the string as one input, so Monaco's auto-closing quotes and braces do not kick in.
        await page.Locator(".jv-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.InsertTextAsync("""{"a": 1 "b": 2}""");

        await Expect(page.Locator("#jv-status")).ToContainTextAsync("1 error");
        await Expect(page.Locator("#jv-problems .loc")).ToHaveTextAsync("1:9");

        // The quick fix inserts the missing comma after 1.
        await page.Locator("#jv-fix").ClickAsync();
        await Expect(page.Locator("#jv-status")).ToContainTextAsync("Valid");

        // Schema on, then a schema that requires "c".
        await page.Locator("#jv-schema-toggle").CheckAsync();
        await page.Locator(".jv-schema-editor .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.InsertTextAsync("""{"type": "object", "required": ["c"]}""");
        await Expect(page.Locator("#jv-status")).ToContainTextAsync("1 schema violation");
        await Expect(page.Locator("#jv-schema")).ToContainTextAsync("missing required property \"c\"");

        // Saves are debounced (500 ms) and then written to SQLite: wait until the last change is stored, then reload.
        await app.WaitForToolStateAsync<NamedText>(JsonValidatorPage.ToolId, "input", input => input.Text.Contains("1,", StringComparison.Ordinal));
        await app.WaitForToolStateAsync<NamedText>(JsonValidatorPage.ToolId, "schema", schema => schema.Text.Contains("required", StringComparison.Ordinal));
        await app.WaitForToolStateSaveToFinishAsync(JsonValidatorPage.ToolId, "schema", "recentSchemas");
        await page.ReloadAsync();
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator("html[data-json-validator-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        await Expect(page.Locator("#jv-restored")).ToContainTextAsync("Restored from last session");
        try
        {
            await Expect(page.Locator("#jv-status")).ToContainTextAsync("1 schema violation");
        }
        catch (Exception ex)
        {
            // Failed in the 1.11.0 and 1.12.0 release runs on CI ("Valid" after the reload, for the whole 15 s) and never
            // locally, even under load. Say what was saved and what the page shows, so the next failure tells us
            // whether the schema was lost when saving or when restoring.
            var store = app.Services.GetRequiredService<IToolStateStore>();
            var schema = await store.GetAsync<NamedText>(JsonValidatorPage.ToolId, "schema", TestContext.Current.CancellationToken);
            var schemaEditor = page.Locator(".jv-schema-editor .view-lines");
            var shown = await schemaEditor.CountAsync() > 0 ? await schemaEditor.InnerTextAsync() : "(no schema editor)";
            Assert.Fail(
                $"After the reload: saved schemaEnabled = {await store.GetAsync<bool?>(JsonValidatorPage.ToolId, "schemaEnabled", TestContext.Current.CancellationToken)}, " +
                $"saved schema = {schema?.Text ?? "(none)"}, schema switch checked = {await page.Locator("#jv-schema-toggle").IsCheckedAsync()}, " +
                $"schema editor shows = {shown}, status = {await page.Locator("#jv-status").InnerTextAsync()}. {ex.Message}");
        }

        await Expect(page.Locator(".jv-code .view-lines")).ToContainTextAsync("\"b\""); // Monaco renders spaces as nbsp, so match one token
    }

    [Fact]
    public async Task Replacing_all_text_by_hand_forgets_the_file_name()
    {
        await app.ResetToolStateAsync(JsonValidatorPage.ToolId);
        var page = await app.NewPageAsync();
        await OpenAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Load sample" }).ClickAsync();
        await Expect(page.Locator("#jv-file-name")).ToHaveTextAsync("orders-9f2c41.json");

        // Typing inside the document keeps the name.
        await page.Locator(".jv-code .view-lines").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.InsertTextAsync(" ");
        await Expect(page.Locator("#jv-file-name")).ToHaveTextAsync("orders-9f2c41.json");

        await page.Keyboard.PressAsync("ControlOrMeta+a");
        await page.Keyboard.InsertTextAsync("""{"x": 1}""");
        await Expect(page.Locator("#jv-file-name")).ToHaveTextAsync("untitled.json");

        // That edit's save (input, schemaEnabled, schema, recentSchemas) must not outlive this test. Wait for the new
        // name, not the text: over a selection Monaco types `{` and `"` around the old text (autoSurround), so the
        // stored text is not exactly what was inserted, and the v1.15.1 CI run waited 30 s for it in vain.
        await app.WaitForToolStateAsync<NamedText>(JsonValidatorPage.ToolId, "input", input => input.FileName == JsonValidatorPage.UntitledName);
        await app.WaitForToolStateSaveToFinishAsync(JsonValidatorPage.ToolId, "input", "recentSchemas");
    }

    private static async Task OpenAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/json-validator");
        await page.Locator("html[data-json-validator-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await page.Locator(".jv-code .monaco-editor").WaitForAsync();
    }
}
