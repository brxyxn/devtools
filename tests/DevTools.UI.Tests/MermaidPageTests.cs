using Bunit;
using DevTools.Core.Mermaid;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Mermaid;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The Mermaid Editor page in the full shell, with Monaco and mermaid-interop.js faked.</summary>
public class MermaidPageTests : ShellTestContext
{
    private const string Tool = MermaidPage.ToolId;

    private static readonly string _flowchart = MermaidSource.Templates.First(t => t.Id == "flowchart").Source;

    // The flowchart template with the "}" of line 7 ("  E --> F{Payment OK?}") taken out.
    private static readonly string _broken = _flowchart.Replace("F{Payment OK?}", "F{Payment OK?", StringComparison.Ordinal);

    private static string Text(IRenderedComponent<MainLayout> layout, string selector) => layout.Find(selector).TextContent.Trim();

    // A saved diagram that the page reopens, as after a restart.
    private Diagram RestoreSaved(string name = "checkout-flow", string? source = null)
    {
        var row = Diagrams.Seed(name, source ?? _flowchart);
        ToolState.Values[$"{Tool}/{MermaidPage.UiKey}"] = new MermaidUi(row.Id);
        return row;
    }

    private IRenderedComponent<MainLayout> RenderRestored()
    {
        var layout = RenderShell<MermaidPage>();
        layout.WaitForAssertion(() => Assert.Contains("Rendered in", Text(layout, "#mm-status")));
        return layout;
    }

    // What codeEditor.js sends when the text changes: the newest editor (the page recreates it per diagram).
    private Task TypeAsync(IRenderedComponent<MainLayout> layout, string text)
    {
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].Last().Arguments[1]!).Value;
        return layout.InvokeAsync(() => callbacks.OnEditorChanged(7, text, text.Length));
    }

    // ---------- states ----------

    [Fact]
    public void Empty_state_offers_the_templates_and_no_diagram_is_open()
    {
        var layout = RenderShell<MermaidPage>();

        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("#mm-empty")));
        Assert.Equal(6, layout.FindAll("#mm-empty .tpl-grid button").Count);
        Assert.Contains("No diagram open", Text(layout, "#mm-name"));
        Assert.Empty(layout.FindAll("#mm-canvas"));
    }

    [Fact]
    public void Reopens_the_last_diagram_and_lists_it_in_the_drawer()
    {
        var row = RestoreSaved();

        var layout = RenderRestored();

        Assert.Equal("checkout-flow.mmd", Text(layout, "#mm-name"));
        var item = layout.Find($".dg[data-id='{row.Id}']");
        Assert.Contains("is-active", item.ClassList);
        Assert.Contains("flowchart", item.TextContent);
        Assert.Empty(layout.FindAll("#mm-dirty"));
        Assert.Contains("Restored from last session", Text(layout, "#mm-restored"));
    }

    // ---------- theme (v1.9.1) ----------

    [Fact]
    public void A_new_diagram_renders_with_mermaids_light_default_theme()
    {
        var layout = RenderShell<MermaidPage>();
        layout.WaitForElement("#mm-empty");

        layout.Find("#mm-empty .tpl-grid button").Click();

        layout.WaitForAssertion(() => Assert.Equal("default", (string?)MermaidJs.Invocations["render"].Last().Arguments[1]));
        Assert.Contains("Default", Text(layout, "#mm-theme"));
    }

    [Fact]
    public void A_saved_diagram_keeps_its_own_theme()
    {
        var row = Diagrams.Seed("dark-flow", _flowchart, theme: DiagramTheme.Match);
        ToolState.Values[$"{Tool}/{MermaidPage.UiKey}"] = new MermaidUi(row.Id);

        var layout = RenderRestored();

        Assert.Equal("match", (string?)MermaidJs.Invocations["render"].Last().Arguments[1]);
        Assert.Contains("Match app", Text(layout, "#mm-theme"));
    }

    // ---------- parse errors ----------

    [Fact]
    public async Task A_parse_error_keeps_the_previous_preview_and_points_at_the_line()
    {
        RestoreSaved();
        MermaidJs.Setup<RenderResult>("render", i => (string?)i.Arguments[0] == _broken)
            .SetResult(new RenderResult(false, 0, 0, 0, new RenderError("Parse error on line 8:\n...got 'NEWLINE'", 8, null)));
        var layout = RenderRestored();

        await TypeAsync(layout, _broken);

        layout.WaitForAssertion(() =>
        {
            Assert.StartsWith("Parse error on line 7: expected “}” to close node", Text(layout, "#mm-error"));
            Assert.Contains("F{Payment OK?", layout.Find("#mm-error .mono").TextContent);
        });
        Assert.Equal("Showing previous preview", Text(layout, "#mm-badge"));
        Assert.Contains("is-stale", layout.Find("#mm-canvas").ClassList);
        Assert.Contains("Line 7, Col 22", Text(layout, "#mm-foot-pos"));
        Assert.Equal("✕ Parse error on line 7", Text(layout, "#mm-status"));
        Assert.Equal("Showing previous preview · unsaved changes", Text(layout, "#mm-status-detail"));
        Assert.NotNull(layout.Find("#mm-dirty"));
    }

    [Fact]
    public async Task Fixing_the_error_renders_again_and_clears_the_callout()
    {
        RestoreSaved();
        MermaidJs.Setup<RenderResult>("render", i => (string?)i.Arguments[0] == _broken)
            .SetResult(new RenderResult(false, 0, 0, 0, new RenderError("Parse error on line 8:\n...got 'NEWLINE'", 8, null)));
        var layout = RenderRestored();
        await TypeAsync(layout, _broken);
        layout.WaitForElement("#mm-error");

        await TypeAsync(layout, _flowchart);

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#mm-error")));
        Assert.Contains("Rendered in", Text(layout, "#mm-badge"));
        Assert.DoesNotContain("is-stale", layout.Find("#mm-canvas").ClassList);
        Assert.Empty(layout.FindAll("#mm-dirty"));
    }

    // ---------- export dialog ----------

    [Fact]
    public void Switching_the_export_format_changes_the_extension_the_scale_and_the_button()
    {
        RestoreSaved();
        var layout = RenderRestored();

        layout.Find("#mm-export").Click();
        layout.WaitForAssertion(() => Assert.Equal("Export PNG", Text(layout, "#mm-exp-go")));
        Assert.Equal(".png", Text(layout, "#mm-exp-ext"));
        Assert.Equal("checkout-flow@2x", layout.Find("#mm-exp-name").GetAttribute("value"));
        Assert.Contains("2x · 800×600", Text(layout, "#mm-exp-scale"));

        layout.Find("#mm-exp-format [data-format='Svg']").Click();
        layout.WaitForAssertion(() => Assert.Equal("Export SVG", Text(layout, "#mm-exp-go")));
        Assert.Equal(".svg", Text(layout, "#mm-exp-ext"));
        Assert.Equal("checkout-flow", layout.Find("#mm-exp-name").GetAttribute("value"));
        Assert.Empty(layout.FindAll("#mm-exp-scale-field"));

        layout.Find("#mm-exp-format [data-format='Pdf']").Click();
        layout.WaitForAssertion(() => Assert.Equal("Export PDF", Text(layout, "#mm-exp-go")));
        Assert.Equal(".pdf", Text(layout, "#mm-exp-ext"));
        Assert.Equal(new ExportPrefs(ExportFormat.Pdf), ToolState.Values[$"{Tool}/{MermaidPage.ExportKey}"]);
    }

    [Fact]
    public void Export_sends_the_chosen_options_and_says_where_the_file_went()
    {
        RestoreSaved();
        MermaidJs.Setup<ExportOutcome>("exportFile", _ => true).SetResult(new ExportOutcome("downloaded", 800, 600, null, null));
        var layout = RenderRestored();
        layout.Find("#mm-export").Click();
        layout.WaitForElement("#mm-exp-go");

        layout.Find("#mm-exp-go").Click();

        layout.WaitForAssertion(() => Assert.Contains(Services.GetRequiredService<ToastService>().Items, t => t.Message == "Saved checkout-flow@2x.png (800 × 600)"));
        Assert.Empty(layout.FindAll("#mm-export-dlg"));
        Assert.Single(MermaidJs.Invocations["exportFile"]);
    }

    // ---------- delete ----------

    [Fact]
    public async Task Delete_opens_the_next_diagram_and_Undo_puts_the_row_back()
    {
        var older = Diagrams.Seed("older", "sequenceDiagram\n  A->>B: hi\n", Clock.GetUtcNow().UtcDateTime.AddHours(-1));
        var row = RestoreSaved();
        var layout = RenderRestored();
        Assert.Equal(2, layout.FindAll("#mm-list .dg").Count);

        layout.Find($".dg[data-id='{row.Id}'] .mm-delete").Click();

        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("#mm-list .dg")));
        Assert.Equal("older.mmd", Text(layout, "#mm-name"));
        var toasts = Services.GetRequiredService<ToastService>();
        Assert.Equal("Deleted checkout-flow.mmd", toasts.LatestUndoable!.Message);
        Assert.DoesNotContain(Diagrams.Diagrams, d => d.Id == row.Id);

        await layout.InvokeAsync(() => toasts.LatestUndoable!.Undo!());

        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll("#mm-list .dg").Count));
        Assert.Equal("checkout-flow.mmd", Text(layout, "#mm-name"));
        var restored = Assert.Single(Diagrams.Diagrams, d => d.Id == row.Id);
        Assert.Equal(row.CreatedUtc, restored.CreatedUtc);
        Assert.NotNull(layout.Find($".dg[data-id='{older.Id}']"));
    }

    // ---------- split ----------

    [Fact]
    public void Arrow_keys_on_the_divider_move_it_five_percent_and_stop_at_the_limits()
    {
        RestoreSaved();
        var layout = RenderRestored();
        string Basis() => layout.Find("#mm-pane-source").GetAttribute("style")!;
        Assert.Equal("flex-basis: 40%", Basis());

        layout.Find("#mm-divider").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        layout.WaitForAssertion(() => Assert.Equal("flex-basis: 45%", Basis()));

        for (var i = 0; i < 4; i++)
        {
            layout.Find("#mm-divider").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        }

        layout.WaitForAssertion(() => Assert.Equal("flex-basis: 25%", Basis()));
        layout.Find("#mm-divider").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        layout.Find("#mm-divider").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        layout.WaitForAssertion(() => Assert.Equal("flex-basis: 20%", Basis()));
        Assert.Equal("20", layout.Find("#mm-divider").GetAttribute("aria-valuenow"));
        layout.WaitForAssertion(() => Assert.Equal(20, ((MermaidUi)ToolState.Values[$"{Tool}/{MermaidPage.UiKey}"]!).SplitPercent));

        for (var i = 0; i < 12; i++)
        {
            layout.Find("#mm-divider").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        }

        layout.WaitForAssertion(() => Assert.Equal("flex-basis: 75%", Basis()));
    }

    // ---------- save ----------

    [Fact]
    public void Saving_a_new_diagram_asks_for_a_name_and_refuses_a_taken_one()
    {
        Diagrams.Seed("taken", "flowchart LR\n  A --> B\n");
        var layout = RenderShell<MermaidPage>();
        layout.WaitForElement("#mm-empty");
        layout.Find("#mm-empty .tpl-grid button").Click();
        layout.WaitForAssertion(() => Assert.Contains("Rendered in", Text(layout, "#mm-status")));

        layout.Find("#mm-save").Click();
        layout.WaitForElement("#mm-name-input");
        layout.Find("#mm-name-input").Input("TAKEN");
        layout.Find("#mm-name-input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        layout.WaitForAssertion(() => Assert.Equal("A diagram named taken already exists", Text(layout, "#mm-name-error")));

        layout.Find("#mm-name-input").Input("checkout-flow");
        layout.Find("#mm-name-input").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        layout.WaitForAssertion(() => Assert.Equal("checkout-flow.mmd", Text(layout, "#mm-name")));
        Assert.Contains(Diagrams.Diagrams, d => d.Name == "checkout-flow" && d.Source == _flowchart);
        Assert.Equal(2, layout.FindAll("#mm-list .dg").Count);
        Assert.Contains(Services.GetRequiredService<ToastService>().Items, t => t.Message == "Saved checkout-flow.mmd");
    }
}
