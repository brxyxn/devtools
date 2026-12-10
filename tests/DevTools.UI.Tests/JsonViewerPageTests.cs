using System.Text;
using AngleSharp.Dom;
using Bunit;
using DevTools.Core.JsonViewer;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.JsonValidator;
using DevTools.UI.Tools.JsonViewer;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The JSON Viewer page in the full shell, with Monaco and the page's JS faked.</summary>
public class JsonViewerPageTests : ShellTestContext
{
    private const string Tool = JsonViewerPage.ToolId;

    // Small enough to read: every container starts open (two levels below the root, under 100 children each).
    private static readonly string _doc = """
        {
          "user": {
            "first name": "Ana",
            "tags": ["a", "b"],
            "note": "x\ny"
          },
          "count": 2
        }
        """.ReplaceLineEndings("\n");

    // State is saved 500 ms after the last change; a busy CI runner needs more than bUnit's default 1 s.
    private static readonly TimeSpan _saved = TimeSpan.FromSeconds(5);

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(string text, string fileName = "user.json", ViewerTreeState? tree = null, ViewerView? view = null)
    {
        ToolState.Values[$"{Tool}/input"] = new ViewerInput(text, fileName);
        if (tree is not null)
        {
            ToolState.Values[$"{Tool}/treeState"] = tree;
        }

        if (view is not null)
        {
            ToolState.Values[$"{Tool}/view"] = view;
        }
    }

    // The restored tree is built off the circuit, and Virtualize adds its rows in a later render: wait for the
    // status bar's summary (set with the tree) and the last visible row.
    private IRenderedComponent<MainLayout> RenderRestored()
    {
        var layout = RenderShell<JsonViewerPage>();
        layout.WaitForAssertion(() =>
        {
            Assert.NotEmpty(layout.FindAll("#vw-summary"));
            Assert.Contains(layout.FindAll(".vw-row"), r => r.QuerySelector(".vw-k")?.TextContent == "count");
        });
        return layout;
    }

    private static IElement Row(IRenderedComponent<MainLayout> layout, string label) =>
        layout.FindAll(".vw-row").Single(r => (r.QuerySelector(".vw-k") ?? r.QuerySelector(".vw-idx"))!.TextContent == label);

    private static List<string> Labels(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".vw-row").Select(r => (r.QuerySelector(".vw-k") ?? r.QuerySelector(".vw-idx"))!.TextContent).ToList();

    private static string Text(IRenderedComponent<MainLayout> layout, string selector) => layout.Find(selector).TextContent.Trim();

    // ---------- states ----------

    [Fact]
    public void Empty_state_shows_its_heading_text_and_five_buttons()
    {
        var layout = RenderShell<JsonViewerPage>();

        var empty = layout.Find(".vw-empty");
        Assert.Equal("Open any JSON to explore it as a tree", empty.QuerySelector("h3")!.TextContent);
        Assert.Equal("API responses, config files, logs — keys are shown exactly as written, with types and sizes. Large files stay fast.",
            empty.QuerySelector("p")!.TextContent);
        var buttons = empty.QuerySelectorAll(".row-wrap button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(5, buttons.Count);
        Assert.StartsWith("Paste", buttons[0]);
        Assert.Contains("Ctrl", buttons[0]);
        Assert.Equal(["Open file…", "Read clipboard", "Type in Raw view", "Load sample"], buttons[1..]);
        Assert.Contains("Drop a .json, .jsonc or .txt file here", empty.TextContent);
        Assert.Empty(layout.FindAll(".vw-side"));
        Assert.Empty(layout.FindAll("#vw-q"));
    }

    [Fact]
    public void Rows_show_keys_indexes_badges_and_container_sizes()
    {
        Restore(_doc);

        var layout = RenderRestored();

        layout.WaitForAssertion(() => Assert.Equal(["$", "user", "first name", "tags", "0", "1", "note", "count"], Labels(layout)));
        var user = Row(layout, "user");
        Assert.Equal("object {3}", user.QuerySelector(".vw-tb")!.TextContent);
        var userText = _doc[_doc.IndexOf("{\n    \"first", StringComparison.Ordinal)..(_doc.IndexOf("  },", StringComparison.Ordinal) + 3)];
        Assert.Equal($"{Encoding.UTF8.GetByteCount(userText)} B", user.QuerySelector(".vw-sz")!.TextContent);
        Assert.Equal("array [2]", Row(layout, "tags").QuerySelector(".vw-tb")!.TextContent);
        Assert.Equal("\"a\"", Row(layout, "0").QuerySelector(".vw-v")!.TextContent);
        Assert.Equal("string", Row(layout, "0").QuerySelector(".vw-tb")!.TextContent);
        Assert.Null(Row(layout, "count").QuerySelector(".vw-sz"));
        Assert.Equal("number", Row(layout, "count").QuerySelector(".vw-tb")!.TextContent);
        // Escapes stay as written and are highlighted.
        Assert.Equal("\"x\\ny\"", Row(layout, "note").QuerySelector(".vw-v")!.TextContent);
        Assert.Equal("\\n", Row(layout, "note").QuerySelector(".vw-esc")!.TextContent);
        Assert.Contains("Read-only", Text(layout, "#vw-readonly"));
        Assert.Equal("This view never changes your data", layout.Find("#vw-readonly").GetAttribute("data-tip"));
        Assert.Contains("Restored from last session", Text(layout, "#vw-restored"));
        Assert.Equal("Depth 3 · 8 nodes", Text(layout, "#vw-summary"));
    }

    [Fact]
    public void A_twisty_toggles_its_children()
    {
        Restore(_doc);
        var layout = RenderRestored();

        layout.Fire(c => Row(c, "user").QuerySelector(".vw-tw")!, e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal(["$", "user", "count"], Labels(layout)));
        Assert.Equal("false", Row(layout, "user").GetAttribute("aria-expanded"));

        layout.Fire(c => Row(c, "user").QuerySelector(".vw-tw")!, e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal(8, Labels(layout).Count));
    }

    [Fact]
    public void Arrow_keys_on_the_tree_move_expand_and_collapse()
    {
        Restore(_doc, tree: new ViewerTreeState(["$", "$.user", "$.user.tags"], "$.user.tags"));
        var layout = RenderRestored();
        var tree = layout.Find(".vw-tree");
        Assert.Equal("vw-n-3", tree.GetAttribute("aria-activedescendant"));

        tree.KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        layout.WaitForAssertion(() => Assert.DoesNotContain("0", Labels(layout)));
        Assert.Equal("false", Row(layout, "tags").GetAttribute("aria-expanded"));

        layout.Find(".vw-tree").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        layout.WaitForAssertion(() => Assert.Contains("0", Labels(layout)));

        layout.Find(".vw-tree").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        layout.WaitForAssertion(() => Assert.Equal("true", Row(layout, "0").GetAttribute("aria-selected")));

        layout.Find(".vw-tree").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        layout.WaitForAssertion(() => Assert.Equal("true", Row(layout, "1").GetAttribute("aria-selected")));

        layout.Find(".vw-tree").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        layout.WaitForAssertion(() => Assert.Equal("true", Row(layout, "tags").GetAttribute("aria-selected")));
        layout.WaitForAssertion(() => Assert.NotEmpty(ViewerJs.Invocations["revealRow"]));
    }

    [Fact]
    public void Selecting_a_row_fills_the_inspector()
    {
        Restore(_doc);
        var layout = RenderRestored();

        layout.Fire(c => Row(c, "first name"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("$.user['first name']", Text(layout, "#vw-path")));
        Assert.Equal("\"Ana\"", Text(layout, "#vw-value"));
        Assert.Equal("string · 3 chars · 5 B", Text(layout, "#vw-type-line"));
        Assert.Equal("string", Text(layout, "#vw-ins-badge"));
        Assert.Contains("is-sel", Row(layout, "first name").ClassName);

        layout.Fire(c => Row(c, "user"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("object · 3 keys", Text(layout, "#vw-type-line")));
        Assert.StartsWith("{\n  \"first name\": \"Ana\"", layout.Find("#vw-value").TextContent);
    }

    [Fact]
    public void The_path_format_switch_changes_the_path_and_is_saved()
    {
        Restore(_doc, tree: new ViewerTreeState(["$", "$.user"], "$.user['first name']"));
        var layout = RenderRestored();
        Assert.Equal("$.user['first name']", Text(layout, "#vw-path"));

        layout.Fire(c => c.FindAll("#vw-path-fmt button").Single(b => b.TextContent == "JS"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal("data.user[\"first name\"]", Text(layout, "#vw-path")));

        layout.Fire(c => c.FindAll("#vw-path-fmt button").Single(b => b.TextContent == "jq"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal(".user[\"first name\"]", Text(layout, "#vw-path")));

        layout.WaitForAssertion(() => Assert.Equal("jq", Assert.IsType<ViewerView>(ToolState.Values[$"{Tool}/view"]).PathFormat), _saved);
    }

    [Fact]
    public async Task Copy_value_and_copy_path_confirm_with_a_toast()
    {
        ViewerJs.Setup<bool>("copyText", _ => true).SetResult(true);
        Restore(_doc, tree: new ViewerTreeState(["$", "$.user"], "$.user.note"));
        var layout = RenderRestored();
        var shell = layout.Instance;

        await layout.InvokeAsync(() => shell.OnShortcut(JsonViewerTool.CopyValue));
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied value: \"x\\ny\""));
        Assert.Equal("\"x\\ny\"", ViewerJs.Invocations["copyText"].Last().Arguments[0]);

        await layout.InvokeAsync(() => shell.OnShortcut(JsonViewerTool.CopyPath));
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied path: $.user.note"));
    }

    // ---------- search ----------

    [Fact]
    public async Task Search_counts_matches_and_F3_walks_them_opening_parents()
    {
        Restore(_doc, tree: new ViewerTreeState(["$"], null));
        var layout = RenderRestored();
        layout.WaitForAssertion(() => Assert.Equal(["$", "user", "count"], Labels(layout)));

        layout.Find("#vw-q").Input("A");

        // Keys "first name" and "tags", values "Ana" and "a": three nodes. The first is selected and its parent opened.
        layout.WaitForAssertion(() => Assert.Equal("1 of 3", Text(layout, "#vw-match-count")));
        layout.WaitForAssertion(() => Assert.Equal("$.user['first name']", Text(layout, "#vw-path")));
        Assert.Equal(["a", "A", "a"], Row(layout, "first name").QuerySelectorAll("mark").Select(m => m.TextContent));
        Assert.Contains("1 match", Row(layout, "tags").TextContent);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.NextMatch));
        layout.WaitForAssertion(() => Assert.Equal("$.user.tags", Text(layout, "#vw-path")));
        Assert.Equal("2 of 3", Text(layout, "#vw-match-count"));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.NextMatch));
        layout.WaitForAssertion(() => Assert.Equal("$.user.tags[0]", Text(layout, "#vw-path")));
        Assert.Equal("3 of 3", Text(layout, "#vw-match-count"));
        Assert.Contains(Toasts.Items, t => t.Message == "Match 3 of 3 · $.user.tags[0]");
        Assert.Contains("is-cur", Row(layout, "0").ClassName);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.NextMatch));
        layout.WaitForAssertion(() => Assert.Equal("1 of 3", Text(layout, "#vw-match-count")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.PreviousMatch));
        layout.WaitForAssertion(() => Assert.Equal("3 of 3", Text(layout, "#vw-match-count")));

        layout.Fire(c => c.FindAll("#vw-scope button").Single(b => b.TextContent == "Values"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal("1 of 2", Text(layout, "#vw-match-count")));
        layout.WaitForAssertion(() =>
        {
            var search = Assert.IsType<ViewerSearch>(ToolState.Values[$"{Tool}/search"]);
            Assert.Equal(("A", "values"), (search.Query, search.Scope));
        }, _saved);
    }

    // ---------- views ----------

    [Fact]
    public async Task Raw_view_gives_find_and_fold_keys_back_to_the_editor()
    {
        Restore(_doc, tree: new ViewerTreeState(["$", "$.user"], "$.user.note"));
        var layout = RenderRestored();
        Assert.NotNull(Shell.Page.Actions.Single(a => a.Action.Id == JsonViewerTool.Search).Action.Keys);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.ToggleView));

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".vw-tree")));
        foreach (var id in JsonViewerTool.TreeOnlyKeys)
        {
            Assert.Null(Shell.Page.Actions.Single(a => a.Action.Id == id).Action.Keys);
        }

        Assert.NotNull(Shell.Page.Actions.Single(a => a.Action.Id == JsonViewerTool.CopyPath).Action.Keys);
        // Tree → Raw puts the caret on the selected node (line 5: "note").
        layout.WaitForAssertion(() => Assert.Equal([7, 5, 5], EditorJs.Invocations["revealLine"].Last().Arguments.Select(a => (int)a!)));
        layout.WaitForAssertion(() => Assert.Equal("raw", Assert.IsType<ViewerView>(ToolState.Values[$"{Tool}/view"]).Mode), _saved);
    }

    [Fact]
    public async Task Switching_back_from_raw_selects_the_node_at_the_caret()
    {
        Restore(_doc, view: new ViewerView(ViewerView.Raw));
        var layout = RenderShell<JsonViewerPage>();
        layout.WaitForElement("#vw-cursor");
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

        await layout.InvokeAsync(() => callbacks.OnCursorChanged(7, 4, 15)); // inside ["a", "b"]: on "a"
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.ToggleView));

        layout.WaitForAssertion(() => Assert.Equal("$.user.tags[0]", Text(layout, "#vw-path")));
    }

    [Fact]
    public async Task A_raw_edit_rebuilds_the_tree_and_keeps_the_selection()
    {
        Restore(_doc, tree: new ViewerTreeState(["$"], "$.count"));
        var layout = RenderRestored();
        Assert.Equal("2", Text(layout, "#vw-value"));
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

        // What the (hidden) Raw editor reports after an edit: the new text, debounced.
        await layout.InvokeAsync(() => callbacks.OnEditorChanged(7, _doc.Replace("\"count\": 2", "\"count\": 3", StringComparison.Ordinal), 0));

        layout.WaitForAssertion(() => Assert.Equal("3", Text(layout, "#vw-value")));
        Assert.Equal("$.count", Text(layout, "#vw-path"));
        Assert.Equal(["$", "user", "count"], Labels(layout));
    }

    // ---------- errors ----------

    [Fact]
    public async Task A_truncated_document_lists_open_brackets_and_opens_in_the_validator()
    {
        var truncated = "[\n  {\n    \"a\": 1\n  }\n";
        Restore(truncated, "cut.json");
        var layout = RenderShell<JsonViewerPage>();

        layout.WaitForAssertion(() => Assert.Equal("Can’t build the tree: unexpected end of input — line 5, column 1", Text(layout, "#vw-error .callout-title")));
        Assert.Equal("1 bracket is still open: [ from line 1, column 1. The file looks truncated (download cut off at 21 B?).", Text(layout, "#vw-error-detail"));
        Assert.Contains("Go to 5:1", Text(layout, "#vw-go-error"));
        Assert.Contains("Invalid JSON at 5:1", Text(layout, "#vw-status"));
        Assert.Empty(layout.FindAll("#vw-inspector"));
        Assert.Empty(layout.FindAll("#vw-q"));
        Assert.DoesNotContain("is-hidden", layout.Find(".vw-raw").ClassName);
        var marker = Assert.Single(layout.FindComponent<CodeEditor>().Instance.Markers!);
        Assert.Equal((5, 1, "Unexpected end of input — line 5, column 1. Expected ',' or ']'"), (marker.Line, marker.Column, marker.Inline));

        await layout.InvokeAsync(() => layout.Find("#vw-go-error").Click());
        layout.WaitForAssertion(() => Assert.Equal([7, 5, 1], EditorJs.Invocations["revealLine"].Last().Arguments.Select(a => (int)a!)));

        await layout.InvokeAsync(() => layout.Find("#vw-open-validator").Click());
        layout.WaitForAssertion(() => Assert.EndsWith("/tools/json-validator", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Equal(new NamedText(truncated, "cut.json"), ToolState.Values[$"{JsonValidatorPage.ToolId}/input"]);
    }

    // ---------- inputs ----------

    [Fact]
    public async Task Clear_then_undo_restores_the_document()
    {
        Restore(_doc);
        var layout = RenderRestored();

        layout.Find("#vw-clear").Click();

        layout.WaitForElement(".vw-empty");
        Toast? toast = null;
        layout.WaitForAssertion(() => toast = Assert.Single(Toasts.Items, t => t.Undo is not null));
        Assert.Equal($"Cleared user.json ({Encoding.UTF8.GetByteCount(_doc)} B)", toast!.Message);

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForAssertion(() => Assert.Equal(8, Labels(layout).Count));
        Assert.Equal("user.json", Text(layout, "#vw-tree-name"));
    }

    [Fact]
    public void Load_sample_builds_the_orders_tree()
    {
        var layout = RenderShell<JsonViewerPage>();

        layout.Find("#vw-load-sample").Click();

        // Virtualize fills its rows in a render of its own, after the tree box appears.
        layout.WaitForAssertion(() => Assert.Contains("array [248]", Row(layout, "orders").TextContent));
        Assert.Equal(ViewerSamples.FileName, Text(layout, "#vw-tree-name"));
        Assert.Equal("false", Row(layout, "orders").GetAttribute("aria-expanded"));
        Assert.Contains("Parsed in", Text(layout, "#vw-status"));
    }

    [Fact]
    public void A_blocked_clipboard_explains_the_keyboard_paste()
    {
        ViewerJs.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<JsonViewerPage>();

        layout.Fire(c => c.FindAll(".vw-empty button").Single(b => b.TextContent.Contains("Read clipboard")), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal(
            "The browser blocked clipboard access. Paste with Ctrl+V instead — that needs no permission.",
            Assert.Single(Toasts.Items).Message));
    }

    [Fact]
    public async Task Expand_all_and_collapse_all()
    {
        Restore(_doc, tree: new ViewerTreeState(["$"], null));
        var layout = RenderRestored();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.ExpandAll));
        layout.WaitForAssertion(() => Assert.Equal(8, Labels(layout).Count));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(JsonViewerTool.CollapseAll));
        layout.WaitForAssertion(() => Assert.Equal(["$", "user", "count"], Labels(layout)));
    }
}
