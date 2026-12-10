using Bunit;
using DevTools.Core.JsonMinifier;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.JsonMinifier;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The JSON Minifier page in the full shell, with Monaco and the page's JS faked.</summary>
public class JsonMinifierPageTests : ShellTestContext
{
    private const string Tool = JsonMinifierPage.ToolId;

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(string text, string fileName = MinifierSamples.OrderFileName, bool stripJsonc = false) =>
        ToolState.Values[$"{Tool}/input"] = new MinifierInput(text, fileName, stripJsonc);

    // The output editor is the read-only one; its Value is what Monaco shows.
    private static string Output(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance.Value ?? "";

    [Fact]
    public void Empty_state_shows_its_heading_text_and_four_buttons()
    {
        var layout = RenderShell<JsonMinifierPage>();

        var empty = layout.Find(".jm-empty");
        Assert.Equal("Type, paste or drop JSON to minify or pretty-print", empty.QuerySelector("h3")!.TextContent);
        Assert.Equal("Output updates as you type, with the size before and after. Numbers and strings are copied exactly — nothing is re-encoded.",
            empty.QuerySelector("p")!.TextContent);
        var buttons = empty.QuerySelectorAll(".row-wrap button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(4, buttons.Count);
        Assert.StartsWith("Paste", buttons[0]);
        Assert.Contains("Ctrl", buttons[0]);
        Assert.Equal(["Open file…", "Read clipboard", "Load sample"], buttons[1..]);
        Assert.Contains("Drop a .json or .jsonc file here", empty.TextContent);
        Assert.Contains("is-empty", layout.Find(".jm-page").ClassName);
        Assert.Empty(layout.FindAll("#jm-sizes"));
    }

    [Fact]
    public void A_restored_sample_shows_sizes_badge_bars_and_lines()
    {
        Restore(MinifierSamples.Order);

        var layout = RenderShell<JsonMinifierPage>();

        layout.WaitForElement("#jm-sizes");
        Assert.Equal("12.4 KB", layout.Find("#jm-size-in").TextContent);
        Assert.Equal("7.1 KB", layout.Find("#jm-size-out").TextContent);
        var badge = layout.Find("#jm-change");
        Assert.Equal("−42.7%", badge.TextContent);
        Assert.Contains("badge-ok", badge.ClassName);
        Assert.Contains("width:57.3%", layout.Find("#jm-bar-out").GetAttribute("style"));
        Assert.Equal("418 lines → 1 line", layout.Find("#jm-lines").TextContent);
        Assert.Equal("order-ord_9f2c41.min.json", layout.Find("#jm-out-name").TextContent);
        Assert.Equal("soft wrap · 1 line", layout.Find("#jm-out-foot").TextContent);
        Assert.Contains("Valid JSON", layout.Find("#jm-status").TextContent);
        Assert.Contains("Restored from last session", layout.Find("#jm-restored").TextContent);
        Assert.Contains("4 spaces · 12.4 KB", layout.Find(".jm-input .editor-foot").TextContent);

        var output = Output(layout);
        Assert.DoesNotContain('\n', output);
        Assert.Contains("\"price\":89.0", output);
        Assert.Contains("\"total\":1874.50", output);
        Assert.Contains("\"notes\":\"Leave at reception\\nRing twice\"", output);
        Assert.Contains("Ana Müller-Ruiz", output);
        Assert.True(layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance.WordWrap);
    }

    [Fact]
    public void Indent_is_inert_while_minifying_and_picking_tab_switches_to_pretty_print()
    {
        Restore(MinifierSamples.Order);
        var layout = RenderShell<JsonMinifierPage>();
        layout.WaitForElement("#jm-sizes");

        var indent = layout.Find("#jm-indent-opt");
        Assert.Contains("is-off", indent.ClassName);
        Assert.True(indent.HasAttribute("inert"));
        Assert.Equal("true", indent.GetAttribute("aria-disabled"));

        // The real browser ignores clicks on an inert element; the palette action does the same thing.
        layout.Fire(c => c.FindAll("#jm-indent button").Single(b => b.TextContent == "Tab"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("tabs · 418 lines", layout.Find("#jm-out-foot").TextContent));
        Assert.DoesNotContain("is-off", layout.Find("#jm-indent-opt").ClassName);
        Assert.False(layout.Find("#jm-indent-opt").HasAttribute("inert"));
        Assert.Contains("is-on", layout.FindAll("#jm-mode button").Single(b => b.TextContent.Contains("Pretty-print")).ClassName);
        Assert.StartsWith("{\n\t\"id\": \"ord_9f2c41\",\n\t\"createdAt\"", Output(layout));
        Assert.Equal("order-ord_9f2c41.pretty.json", layout.Find("#jm-out-name").TextContent);
        Assert.Equal("418 lines → 418 lines", layout.Find("#jm-lines").TextContent);
        Assert.False(layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance.WordWrap);
    }

    [Fact]
    public async Task Options_are_saved_and_restored()
    {
        ToolState.Values[$"{Tool}/options"] = new MinifierOptions("pretty", "4", SortKeys: false);
        Restore("""{"b":[1,2],"a":{}}""", "a.json");

        var layout = RenderShell<JsonMinifierPage>();

        layout.WaitForElement("#jm-sizes");
        Assert.Equal("{\n    \"b\": [\n        1,\n        2\n    ],\n    \"a\": {}\n}", Output(layout));
        Assert.Contains("is-on", layout.FindAll("#jm-indent button").Single(b => b.TextContent == "4 spaces").ClassName);
        Assert.Equal("Options saved · Pretty-print · 4 spaces", layout.Find("#jm-options-saved").TextContent);

        layout.Fire(c => c.FindAll("#jm-mode button").Single(b => b.TextContent.Contains("Minify")), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("""{"b":[1,2],"a":{}}""", Output(layout)));
        var expected = new MinifierOptions("minify", "4", false);
        await WaitForToolStateAsync<MinifierOptions>($"{Tool}/options", o => o == expected);
        Assert.Equal("Options saved · Minify", layout.Find("#jm-options-saved").TextContent);
    }

    [Fact]
    public async Task Sort_keys_changes_the_output_only()
    {
        const string input = """{"b":1,"a":{"d":2,"c":3}}""";
        Restore(input, "a.json");
        var layout = RenderShell<JsonMinifierPage>();
        layout.WaitForElement("#jm-sizes");

        layout.Find("#jm-sort").Change(true);

        layout.WaitForAssertion(() => Assert.Equal("""{"a":{"c":3,"d":2},"b":1}""", Output(layout)));
        Assert.Contains(Toasts.Items, t => t.Message == "Sort keys on — output only, input untouched");
        var inputEditor = layout.FindComponents<CodeEditor>().Single(e => !e.Instance.ReadOnly).Instance;
        Assert.Equal(input, inputEditor.Value);
        await WaitForToolStateAsync<MinifierInput>($"{Tool}/input", i => i.Text == input);
        await WaitForToolStateAsync<MinifierOptions>($"{Tool}/options", o => o.SortKeys);
    }

    [Fact]
    public async Task Jsonc_shows_the_callout_and_strip_produces_output_until_undone()
    {
        Restore(MinifierSamples.AppSettingsJsonc, MinifierSamples.AppSettingsFileName);
        var layout = RenderShell<JsonMinifierPage>();

        layout.WaitForElement("#jm-callout");
        Assert.Equal("Invalid JSON — unexpected character '/' at line 3, column 5", layout.Find("#jm-callout .callout-title").TextContent);
        Assert.Contains("This looks like JSONC (e.g. appsettings or tsconfig): 2 comments and 1 trailing comma found.", layout.Find("#jm-callout").TextContent);
        Assert.Contains("Changes the output only — your input stays as typed.", layout.Find("#jm-callout").TextContent);
        Assert.Equal("No output — fix the input, or strip comments to continue.", layout.Find("#jm-no-output").TextContent.Trim());
        Assert.Contains("1 error", layout.Find("#jm-badge").TextContent);
        Assert.Contains("Invalid at 3:5", layout.Find("#jm-status").TextContent);
        Assert.Empty(layout.FindAll("#jm-sizes"));
        Assert.True(layout.Find("#jm-copy").HasAttribute("disabled"));
        Assert.True(layout.Find("#jm-download").HasAttribute("disabled"));
        var marker = Assert.Single(layout.FindComponents<CodeEditor>().Single(e => !e.Instance.ReadOnly).Instance.Markers!);
        Assert.Equal((3, 5), (marker.Line, marker.Column));
        Assert.Equal("Unexpected '/' — line 3, column 5", marker.Inline);

        layout.Find("#jm-strip").Click();

        layout.WaitForElement("#jm-sizes");
        Assert.Empty(layout.FindAll("#jm-callout"));
        Assert.StartsWith("""{"Logging":{"LogLevel":{"Default":"Information"}},"ConnectionStrings":""", Output(layout));
        // DEV NOTE: the toast is shown after the re-run's render, so on a loaded machine it can lag #jm-sizes: wait for it.
        layout.WaitForAssertion(() => Assert.Single(Toasts.Items, t => t.Undo is not null));
        var toast = Toasts.Items.Single(t => t.Undo is not null);
        Assert.Equal("Removed 2 comments and 1 trailing comma — minified", toast.Message);
        Assert.Equal(MinifierSamples.AppSettingsJsonc, layout.FindComponents<CodeEditor>().Single(e => !e.Instance.ReadOnly).Instance.Value);

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForElement("#jm-callout");
        Assert.NotNull(layout.Find("#jm-strip"));
    }

    [Fact]
    public void Strip_button_says_pretty_print_in_pretty_mode()
    {
        ToolState.Values[$"{Tool}/options"] = new MinifierOptions("pretty");
        Restore(MinifierSamples.AppSettingsJsonc, MinifierSamples.AppSettingsFileName);

        var layout = RenderShell<JsonMinifierPage>();

        layout.WaitForAssertion(() => Assert.Equal("Strip comments and pretty-print", layout.Find("#jm-strip").TextContent.Trim()));
    }

    [Fact]
    public void Copy_and_download_use_the_output()
    {
        MinifierJs.Setup<bool>("copyText", _ => true).SetResult(true);
        MinifierJs.Setup<string>("download", _ => true).SetResult("downloaded");
        Restore(MinifierSamples.Order);
        var layout = RenderShell<JsonMinifierPage>();
        layout.WaitForElement("#jm-sizes");

        layout.Find("#jm-copy").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied output (7.1 KB)"));
        Assert.Equal(Output(layout), MinifierJs.Invocations["copyText"].Single().Arguments[0]);

        layout.Find("#jm-download").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Saved order-ord_9f2c41.min.json"));
        var download = MinifierJs.Invocations["download"].Single();
        Assert.Equal("order-ord_9f2c41.min.json", download.Arguments[0]);
        Assert.Equal(Output(layout), download.Arguments[1]);
        Assert.Equal(false, download.Arguments[2]); // the web channel downloads; only the desktop window asks where
    }

    [Fact]
    public async Task Clear_then_undo_restores_the_text_and_name()
    {
        Restore(MinifierSamples.Order);
        var layout = RenderShell<JsonMinifierPage>();
        layout.WaitForElement("#jm-sizes");

        layout.Find("#jm-clear").Click();

        layout.WaitForElement(".jm-empty");
        Toast? toast = null;
        layout.WaitForAssertion(() => toast = Assert.Single(Toasts.Items, t => t.Undo is not null));
        Assert.Equal("Cleared order-ord_9f2c41.json (12.4 KB)", toast!.Message);

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForElement("#jm-sizes");
        Assert.Equal(MinifierSamples.OrderFileName, layout.Find("#jm-file-name").TextContent);
    }

    [Fact]
    public async Task Typing_updates_the_output_and_replacing_everything_resets_the_name()
    {
        Restore(MinifierSamples.Order);
        var layout = RenderShell<JsonMinifierPage>();
        layout.WaitForElement("#jm-sizes");
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

        await layout.InvokeAsync(() => callbacks.OnEditorReplaced(7));
        await layout.InvokeAsync(() => callbacks.OnEditorChanged(7, "{ \"x\" : [ 1.50, \"\\n\" ] }", 24));

        layout.WaitForAssertion(() => Assert.Equal("""{"x":[1.50,"\n"]}""", Output(layout)));
        Assert.Equal(JsonMinifierPage.UntitledName, layout.Find("#jm-file-name").TextContent);
        Assert.Equal("untitled.min.json", layout.Find("#jm-out-name").TextContent);
        Assert.Empty(layout.FindAll("#jm-restored"));
    }

    [Fact]
    public void Blocked_clipboard_explains_the_keyboard_paste()
    {
        MinifierJs.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<JsonMinifierPage>();

        layout.Fire(c => c.FindAll(".jm-empty button").Single(b => b.TextContent.Contains("Read clipboard")), e => e.Click());

        var toast = Assert.Single(Toasts.Items);
        Assert.Equal("The browser blocked clipboard access. Paste with Ctrl+V in the input editor instead — that needs no permission.", toast.Message);
    }

    [Fact]
    public void Palette_lists_the_spec_actions_in_order()
    {
        var tool = new JsonMinifierTool();

        Assert.Equal(
        [
            "Mode: Minify", "Mode: Pretty-print", "Indent with 2 spaces", "Indent with 4 spaces", "Indent with tabs", "Toggle sort keys",
            "Copy output", "Download output", "Strip comments and trailing commas (JSONC)", "Open JSON file…", "Paste JSON",
            "Read from clipboard", "Load sample JSON", "Clear input",
        ], tool.Actions.Select(a => a.Label));
        Assert.Equal(["Alt+Shift+M", "Alt+Shift+P", "Ctrl+Shift+C", "Ctrl+S", "Ctrl+O", "Ctrl+Shift+Backspace"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(Core.Shell.KeyPlatform.Windows)));
        Assert.Equal(["⌥⇧M", "⌥⇧P", "⌘⇧C", "⌘S", "⌘O", "⌘⇧⌫"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(Core.Shell.KeyPlatform.Mac)));
    }
}
