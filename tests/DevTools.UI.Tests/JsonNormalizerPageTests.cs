using Bunit;
using DevTools.Core.JsonNormalizer;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.JsonNormalizer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The JSON Normalizer page in the full shell, with Monaco and the page's JS faked.</summary>
public class JsonNormalizerPageTests : ShellTestContext
{
    private const string Tool = JsonNormalizerPage.ToolId;

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(string text, string fileName = NormalizerSamples.UsersExportFileName) =>
        ToolState.Values[$"{Tool}/input"] = new NormalizerInput(text, fileName);

    private static CodeEditor OutputEditor(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance;

    private static CodeEditor InputEditor(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => !e.Instance.ReadOnly).Instance;

    private static string Output(IRenderedComponent<MainLayout> layout) => OutputEditor(layout).Value ?? "";

    private IRenderedComponent<MainLayout> RenderSample()
    {
        Restore(NormalizerSamples.UsersExport);
        var layout = RenderShell<JsonNormalizerPage>();
        layout.WaitForElement("#jn-summary");
        return layout;
    }

    private EditorCallbacks InputCallbacks() =>
        ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

    [Fact]
    public void Empty_state_shows_its_heading_text_and_four_buttons()
    {
        var layout = RenderShell<JsonNormalizerPage>();

        var empty = layout.Find(".jn-empty");
        Assert.Equal("Type, paste or drop JSON to rename its keys", empty.QuerySelector("h3")!.TextContent);
        Assert.Equal("Output updates as you type. Values are never changed — only property names, with a report of every rename and any collisions.",
            empty.QuerySelector("p")!.TextContent);
        var buttons = empty.QuerySelectorAll(".row-wrap button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(4, buttons.Count);
        Assert.StartsWith("Paste", buttons[0]);
        Assert.Contains("Ctrl", buttons[0]);
        Assert.Equal(["Open file…", "Read clipboard", "Load sample"], buttons[1..]);
        Assert.Contains("Drop a .json file here — or click into the input editor and start typing.", empty.TextContent);
        Assert.Contains("is-empty", layout.Find(".jn-page").ClassName);
        Assert.Empty(layout.FindAll("#jn-summary"));
        Assert.Empty(layout.FindAll("#jn-collision"));
    }

    [Fact]
    public void Restored_sample_shows_counts_collision_and_decorations()
    {
        var layout = RenderSample();

        Assert.Equal("38 keys renamed", layout.Find("#jn-renamed").TextContent);
        Assert.Equal("· 17 already snake_case · 1 collision", layout.Find("#jn-counts").TextContent);
        Assert.Equal("1 key collision at $.Users[0].profile", layout.Find("#jn-collision-title").TextContent);
        Assert.Equal("\"user_id\" and \"userId\" both map to \"user_id\". Kept the first, renamed the second to \"user_id_2\". No values were lost.",
            layout.Find("#jn-collision-text").TextContent);
        Assert.Contains("Show in output (line 10)", layout.Find("#jn-show").TextContent);
        Assert.Contains("callout-warn", layout.Find("#jn-collision").ClassName);
        Assert.Equal("users-export.snake.json", layout.Find("#jn-out-name").TextContent);
        Assert.Equal("input · mixed case", layout.Find("#jn-input-style").TextContent);
        Assert.Contains("38 keys renamed", layout.Find("#jn-status").TextContent);
        Assert.Contains("1 collision", layout.Find("#jn-status-collisions").TextContent);
        Assert.Contains("Restored from last session", layout.Find("#jn-restored").TextContent);
        Assert.Contains("dotted", layout.Find("#jn-legend").TextContent);

        var output = OutputEditor(layout);
        Assert.Contains("\"user_id_2\": \"legacy-0091\"", output.Value);
        Assert.Equal(38, output.Highlights!.Count);
        Assert.Contains(new EditorHighlight(2, 3, 15, "dt-renamed"), output.Highlights); // "request_id"
        var marker = Assert.Single(output.Markers!);
        Assert.Equal((10, 9), (marker.Line, marker.Column));
        Assert.Equal(MarkerSeverity.Warning, marker.Severity);
        Assert.Equal("collision — was \"userId\"", marker.Inline);
    }

    [Fact]
    public async Task Case_buttons_re_render_and_save_the_option()
    {
        var layout = RenderSample();

        // DEV NOTE: find and click in one dispatcher turn. Read separately, a late render from the restore can replace the
        // button in between, and bUnit then reports "no event handler with ID …" (seen under load before v1.4.0).
        await layout.InvokeAsync(() => layout.FindAll("#jn-case button").Single(b => b.TextContent == "camelCase").Click());

        layout.WaitForAssertion(() => Assert.Contains("\"requestId\": \"req_01JE6Y\"", Output(layout)));
        Assert.Equal("users-export.camel.json", layout.Find("#jn-out-name").TextContent);
        Assert.Equal("true", layout.FindAll("#jn-case button").Single(b => b.TextContent == "camelCase").GetAttribute("aria-pressed"));
        await WaitForToolStateAsync<NormalizerOptions>($"{Tool}/options", o => o.Case == "camel");
        Assert.Equal("Options saved · camelCase · recursive · acronyms as words", layout.Find("#jn-options-saved").TextContent);
    }

    [Fact]
    public async Task Recursive_acronyms_and_sort_write_the_options()
    {
        var layout = RenderSample();

        layout.Find("#jn-recursive").Change(false);
        layout.WaitForAssertion(() => Assert.Contains("\"lastLoginAt\"", Output(layout)));
        Assert.Contains("\"request_id\"", Output(layout));

        layout.Find("#jn-acronyms").Click();
        layout.Find("#jn-acronyms ~ .combo-list .combo-option[data-value='Preserve']").Click();
        layout.WaitForAssertion(() => Assert.Contains("\"request_ID\"", Output(layout)));

        layout.Find("#jn-sort").Change(true);
        layout.WaitForAssertion(() => Assert.StartsWith("{\n  \"HTTPS_redirect\": true,", Output(layout)));
        Assert.Contains(Toasts.Items, t => t.Message == "Sort keys on");
        Assert.Equal(NormalizerSamples.UsersExport, InputEditor(layout).Value);

        var expected = new NormalizerOptions("snake", false, "preserve", true, "keepFirst");
        await WaitForToolStateAsync<NormalizerOptions>($"{Tool}/options", o => o == expected);
        Assert.Equal("Options saved · snake_case · top level only · acronyms preserved · sorted", layout.Find("#jn-options-saved").TextContent);
    }

    [Fact]
    public async Task Choose_reveals_the_rules_and_each_rule_explains_itself()
    {
        var layout = RenderSample();
        Assert.Empty(layout.FindAll("#jn-choices"));

        layout.Find("#jn-choose").Click();

        // DEV NOTE: wait, don't read at once. If the page is still finishing earlier async work (a loaded CI runner),
        // the click is queued and Click() returns before the re-render: the v1.3.0 release failed here with 0 radios.
        layout.WaitForAssertion(() => Assert.Equal(4, layout.FindAll("#jn-choices input[type=radio]").Count));
        var radios = layout.FindAll("#jn-choices input[type=radio]");
        Assert.True(radios[0].HasAttribute("checked"));
        Assert.Contains("Keep first, suffix the rest", layout.Find("#jn-choices").TextContent);

        await layout.InvokeAsync(() => layout.FindAll("#jn-choices input")[1].Change(true));
        layout.WaitForAssertion(() => Assert.Contains("Kept the second, renamed the first to \"user_id_2\"", layout.Find("#jn-collision-text").TextContent));
        // DEV NOTE: the callout's text follows the chosen rule at once; the output arrives with the re-run, which can be
        // a render later on a loaded runner (v1.4.0's CI read the old output here). So the output is waited for too.
        layout.WaitForAssertion(() => Assert.Contains("\"user_id_2\": \"u-48213\",\n        \"user_id\": \"legacy-0091\"", Output(layout)));
        // The toast is shown after the re-run, so it is waited for as well.
        layout.WaitForAssertion(() => Assert.Single(Toasts.Items, t => t.Undo is not null));
        var toast = Toasts.Items.Single(t => t.Undo is not null);
        Assert.Equal("Collision rule updated — output re-rendered", toast.Message);

        await layout.InvokeAsync(() => layout.FindAll("#jn-choices input")[2].Change(true));
        layout.WaitForAssertion(() => Assert.Contains("Left both keys unrenamed. Output is mixed case.", layout.Find("#jn-collision-text").TextContent));
        layout.WaitForAssertion(() => Assert.Contains("\"user_id\": \"u-48213\",\n        \"userId\": \"legacy-0091\"", Output(layout)));
        layout.WaitForAssertion(() => Assert.Equal("collision — left as \"userId\"", Assert.Single(OutputEditor(layout).Markers!).Inline));
        layout.WaitForAssertion(() => Assert.NotEqual(toast.Id, Toasts.Items.Last(t => t.Undo is not null).Id));
        var second = Toasts.Items.Last(t => t.Undo is not null);

        layout.Fire(c => c.FindAll("#jn-choices input")[3], e => e.Change(true));
        layout.WaitForAssertion(() => Assert.Contains("callout-err", layout.Find("#jn-collision").ClassName));
        Assert.Equal("Stopped: 1 key collision at $.Users[0].profile", layout.Find("#jn-collision-title").TextContent);
        Assert.Equal("No output while collisions exist — pick another collision rule.", layout.Find("#jn-no-output").TextContent.Trim());
        Assert.True(layout.Find("#jn-copy").HasAttribute("disabled"));
        Assert.True(layout.Find("#jn-download").HasAttribute("disabled"));
        Assert.Empty(layout.FindAll("#jn-show"));

        layout.WaitForAssertion(() => Assert.NotEqual(second.Id, Toasts.Items.Last(t => t.Undo is not null).Id));
        var last = Toasts.Items.Last(t => t.Undo is not null);
        await layout.InvokeAsync(() => Toasts.UndoAsync(last.Id));

        layout.WaitForAssertion(() => Assert.Contains("Left both keys unrenamed", layout.Find("#jn-collision-text").TextContent));
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#jn-no-output")));
    }

    [Fact]
    public async Task Invalid_input_dims_the_last_valid_output()
    {
        var layout = RenderSample();
        var before = Output(layout);

        await layout.InvokeAsync(() => InputCallbacks().OnEditorChanged(7, NormalizerSamples.UsersExportBroken, NormalizerSamples.UsersExportBroken.Length));

        layout.WaitForElement("#jn-error");
        Assert.Equal("Input is not valid JSON — line 13, column 7", layout.Find("#jn-error .callout-title").TextContent);
        Assert.StartsWith("Trailing comma: expected a property name after ',' on line 12.", layout.Find("#jn-error .small").TextContent);
        Assert.Equal("Last valid output", layout.Find("#jn-stale").TextContent);
        Assert.Contains("is-stale", layout.Find(".jn-output").ClassName);
        Assert.Contains("1 error", layout.Find("#jn-badge").TextContent);
        Assert.Contains("Invalid input at 13:7", layout.Find("#jn-status").TextContent);
        Assert.Empty(layout.FindAll("#jn-collision"));
        Assert.Empty(layout.FindAll("#jn-summary"));
        Assert.Equal(before, Output(layout));
        Assert.False(layout.Find("#jn-copy").HasAttribute("disabled"));
        var marker = Assert.Single(InputEditor(layout).Markers!);
        Assert.Equal("Expected a property name after ',' — line 13, column 7", marker.Inline);
    }

    [Fact]
    public void Invalid_input_without_a_previous_result_says_so()
    {
        Restore(NormalizerSamples.UsersExportBroken);

        var layout = RenderShell<JsonNormalizerPage>();

        layout.WaitForElement("#jn-error");
        Assert.Equal("No output yet — fix the input.", layout.Find("#jn-no-output").TextContent.Trim());
        Assert.Empty(layout.FindAll("#jn-stale"));
        Assert.True(layout.Find("#jn-copy").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Output_to_input_and_clear_both_undo()
    {
        var layout = RenderSample();

        await layout.InvokeAsync(() => layout.Find("#jn-swap").Click());

        layout.WaitForAssertion(() => Assert.Equal("users-export.snake.json", layout.Find("#jn-file-name").TextContent));
        Assert.StartsWith("{\n  \"request_id\"", InputEditor(layout).Value);
        // The toast follows the re-run that the new input starts, so it can lag the file name on a loaded machine.
        layout.WaitForAssertion(() => Assert.Single(Toasts.Items, t => t.Message == "Output moved to input"));
        var swap = Toasts.Items.Single(t => t.Message == "Output moved to input");
        Assert.NotNull(swap.Undo);
        await layout.InvokeAsync(() => Toasts.UndoAsync(swap.Id));
        layout.WaitForAssertion(() => Assert.Equal(NormalizerSamples.UsersExport, InputEditor(layout).Value));
        Assert.Equal(NormalizerSamples.UsersExportFileName, layout.Find("#jn-file-name").TextContent);

        await layout.InvokeAsync(() => layout.Find("#jn-clear").Click());
        layout.WaitForElement(".jn-empty");
        Toast? clear = null;
        layout.WaitForAssertion(() => clear = Assert.Single(Toasts.Items, t => t.Message.StartsWith("Cleared", StringComparison.Ordinal)));
        Assert.Equal("Cleared users-export.json (1.8 KB)", clear!.Message);
        await layout.InvokeAsync(() => Toasts.UndoAsync(clear.Id));
        layout.WaitForElement("#jn-summary");
    }

    [Fact]
    public void Copy_download_and_copy_map_use_the_result()
    {
        NormalizerJs.Setup<bool>("copyText", _ => true).SetResult(true);
        NormalizerJs.Setup<string>("download", _ => true).SetResult("downloaded");
        var layout = RenderSample();

        layout.Find("#jn-copy").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message.StartsWith("Copied output (", StringComparison.Ordinal)));
        Assert.Equal(Output(layout), NormalizerJs.Invocations["copyText"][0].Arguments[0]);

        layout.Find("#jn-download").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Saved users-export.snake.json"));
        Assert.Equal("users-export.snake.json", NormalizerJs.Invocations["download"].Single().Arguments[0]);

        layout.Find("#jn-copy-map").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied rename map as CSV (38 rows)"));
        var csv = (string)NormalizerJs.Invocations["copyText"][1].Arguments[0]!;
        Assert.StartsWith("path,before,after,collision\r\n$,requestID,request_id,false\r\n", csv);
        Assert.Contains("$.Users[0].profile,userId,user_id_2,true", csv);
    }

    [Fact]
    public void Blocked_clipboard_explains_the_keyboard_paste()
    {
        NormalizerJs.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<JsonNormalizerPage>();

        layout.Fire(c => c.FindAll(".jn-empty button").Single(b => b.TextContent.Contains("Read clipboard")), e => e.Click());

        var toast = Assert.Single(Toasts.Items);
        Assert.Equal("The browser blocked clipboard access. Paste with Ctrl+V in the input editor instead — that needs no permission.", toast.Message);
    }

    [Fact]
    public void Palette_lists_the_spec_actions_in_order()
    {
        var tool = new JsonNormalizerTool();

        Assert.Equal(
        [
            "Target case: PascalCase", "Target case: camelCase", "Target case: snake_case", "Toggle sort keys", "Copy output",
            "Download output", "Use output as input", "Resolve key collisions…", "Open JSON file…", "Paste JSON",
            "Read from clipboard", "Load sample JSON", "Clear input",
        ], tool.Actions.Select(a => a.Label));
        Assert.Equal(["Alt+Shift+P", "Alt+Shift+M", "Alt+Shift+S", "Ctrl+Shift+C", "Ctrl+S", "Ctrl+O", "Ctrl+Shift+Backspace"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(Core.Shell.KeyPlatform.Windows)));
        Assert.Equal(["⌥⇧P", "⌥⇧M", "⌥⇧S", "⌘⇧C", "⌘S", "⌘O", "⌘⇧⌫"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(Core.Shell.KeyPlatform.Mac)));
    }
}
