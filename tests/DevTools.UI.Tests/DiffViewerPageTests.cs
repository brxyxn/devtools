using Bunit;
using DevTools.Core.Diff;
using DevTools.Core.Shell;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.DiffViewer;
using Microsoft.Extensions.DependencyInjection;

namespace DevTools.UI.Tests;

/// <summary>The Diff Viewer page in the full shell, with Monaco and the page's JS faked.</summary>
public class DiffViewerPageTests : ShellTestContext
{
    private const string Tool = DiffViewerPage.ToolId;

    // State is saved 500 ms after the last change; a busy CI runner needs more than bUnit's default 1 s.
    private static readonly TimeSpan _saved = TimeSpan.FromSeconds(5);

    private static string Text(IRenderedComponent<MainLayout> layout, string selector) => layout.Find(selector).TextContent.Trim();

    private void RestoreSample(DiffViewOptions? options = null)
    {
        ToolState.Values[$"{Tool}/left"] = DiffSamples.Left;
        ToolState.Values[$"{Tool}/right"] = DiffSamples.Right;
        ToolState.Values[$"{Tool}/leftName"] = DiffSamples.LeftName;
        ToolState.Values[$"{Tool}/rightName"] = DiffSamples.RightName;
        if (options is not null)
        {
            ToolState.Values[$"{Tool}/options"] = options;
        }
    }

    // The diff of a restored comparison is computed off the circuit: wait for the counter.
    private IRenderedComponent<MainLayout> RenderRestored(string position = "Change 1 of 3")
    {
        var layout = RenderShell<DiffViewerPage>();
        layout.WaitForAssertion(() => Assert.Equal(position, Text(layout, "#df-pos")));
        return layout;
    }

    // ---------- states ----------

    [Fact]
    public void Empty_state_shows_two_drop_zones_and_the_sample_link()
    {
        var layout = RenderShell<DiffViewerPage>();

        var zones = layout.FindAll(".df-drop");
        Assert.Equal(["Left side", "Right side"], zones.Select(z => z.QuerySelector("h3")!.TextContent));
        Assert.All(zones, z => Assert.Equal("Drop a file, paste, or type here — it’s a full editor.", z.QuerySelector("p")!.TextContent));
        Assert.Contains("your last comparison is restored automatically", Text(layout, ".df-empty-hint"));
        Assert.Equal("No changes", Text(layout, "#df-pos"));
        Assert.Equal("Nothing to compare", Text(layout, "#df-status"));
    }

    [Fact]
    public void Load_sample_shows_stats_counter_and_side_headers()
    {
        var layout = RenderShell<DiffViewerPage>();

        layout.Find("#df-load-sample").Click();

        layout.WaitForAssertion(() =>
        {
            Assert.Equal("Change 1 of 3", Text(layout, "#df-pos"));
            Assert.Equal("+4−1~4", Text(layout, "#df-stats"));
        });
        Assert.Empty(layout.FindAll(".df-drop"));
        Assert.Contains("appsettings.json", Text(layout, "#df-head-left"));
        Assert.Contains("36 lines · LF", Text(layout, "#df-head-left"));
        Assert.Contains("39 lines · LF", Text(layout, "#df-head-right"));
        Assert.StartsWith("Diff in", Text(layout, "#df-status").TrimStart('●', ' '));
    }

    [Fact]
    public void Restores_the_last_comparison_and_says_so()
    {
        RestoreSample();

        var layout = RenderRestored();

        Assert.Contains("Restored from last session", Text(layout, "#df-restored"));
        Assert.Contains("appsettings.Staging.json", Text(layout, "#df-head-right"));
        Assert.Single(EditorJs.Invocations["createDiff"]);
    }

    // ---------- change counter ----------

    [Fact]
    public async Task F7_moves_through_the_changes_and_wraps_both_ways()
    {
        RestoreSample();
        var layout = RenderRestored();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.NextChange));
        layout.WaitForAssertion(() => Assert.Equal("Change 2 of 3", Text(layout, "#df-pos")));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.NextChange));
        layout.WaitForAssertion(() => Assert.Equal("Change 3 of 3", Text(layout, "#df-pos")));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.NextChange));
        layout.WaitForAssertion(() => Assert.Equal("Change 1 of 3", Text(layout, "#df-pos")));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.PreviousChange));
        layout.WaitForAssertion(() => Assert.Equal("Change 3 of 3", Text(layout, "#df-pos")));

        // Each move scrolls the editors to the change (diff id 1, 0-based index).
        Assert.Equal([1, 2], EditorJs.Invocations["revealDiffChange"].Last().Arguments);
    }

    [Fact]
    public void Toolbar_arrows_move_like_F7()
    {
        RestoreSample();
        var layout = RenderRestored();

        layout.Find("#df-next").Click();
        layout.WaitForAssertion(() => Assert.Equal("Change 2 of 3", Text(layout, "#df-pos")));
        layout.Find("#df-prev").Click();
        layout.WaitForAssertion(() => Assert.Equal("Change 1 of 3", Text(layout, "#df-pos")));
    }

    [Fact]
    public async Task Apply_shortcut_applies_the_current_change_in_the_editor()
    {
        RestoreSample();
        EditorJs.Setup<bool>("applyDiffChange", _ => true).SetResult(true);
        var layout = RenderRestored();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.NextChange));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.ApplyRight));

        // Diff id 1, change index 1, to the right, with the block from .NET's diff: ConnectionStrings.Orders, line 9 on both sides.
        layout.WaitForAssertion(() =>
        {
            var args = EditorJs.Invocations["applyDiffChange"].Last().Arguments;
            Assert.Equal([1, 1, true], args.Take(3));
            Assert.Equal([9, 1, 9, 1], (int[])args[3]!);
        });
    }

    // ---------- toolbar toggles ----------

    [Fact]
    public void Ignore_whitespace_changes_the_result_and_is_saved()
    {
        ToolState.Values[$"{Tool}/left"] = "if (a == b) {\n  return;\n}\n";
        ToolState.Values[$"{Tool}/right"] = "if (a==b)  {\n\treturn;\n}\n";
        var layout = RenderRestored("Change 1 of 1");
        Assert.Equal("+0−0~2", Text(layout, "#df-stats"));

        layout.Find("#df-ig-ws").Change(true);

        layout.WaitForAssertion(() =>
        {
            Assert.Equal("No changes", Text(layout, "#df-pos"));
            Assert.Equal("+0−0~0", Text(layout, "#df-stats"));
        });
        layout.WaitForAssertion(() => Assert.True(((DiffViewOptions)ToolState.Values[$"{Tool}/options"]!).IgnoreWhitespace), _saved);
        // Monaco is asked for the diff again, since the texts did not change.
        Assert.NotEmpty(EditorJs.Invocations["refreshDiff"]);
    }

    [Fact]
    public void Ignore_case_and_line_endings_toggle_from_the_toolbar()
    {
        ToolState.Values[$"{Tool}/left"] = "SELECT 1\r\n";
        ToolState.Values[$"{Tool}/right"] = "select 1\n";
        ToolState.Values[$"{Tool}/options"] = new DiffViewOptions(IgnoreLineEndings: false);
        var layout = RenderRestored("Change 1 of 1");

        layout.Find("#df-ig-case").Change(true);
        layout.WaitForAssertion(() => Assert.Equal("Change 1 of 1", Text(layout, "#df-pos")));
        layout.Find("#df-ig-eol").Change(true);

        layout.WaitForAssertion(() => Assert.Equal("No changes", Text(layout, "#df-pos")));
    }

    [Fact]
    public void Json_mode_shows_semantic_changes_and_key_order_options()
    {
        RestoreSample();
        var layout = RenderRestored();
        Assert.Empty(layout.FindAll("#df-ig-keys"));

        layout.Find("#df-mode button:last-child").Click();

        layout.WaitForAssertion(() => Assert.Equal(5, layout.FindAll(".df-sem-row").Count));
        Assert.Equal("parsed values · formatting and key order ignored (0 reordered keys hidden)", Text(layout, "#df-semantic-sub"));
        Assert.Contains(layout.FindAll(".df-sem-row"), r => r.TextContent.Contains("$.Logging.LogLevel.Default") && r.TextContent.Contains("\"Information\" → \"Warning\""));
        Assert.Contains(layout.FindAll(".df-sem-row"), r => r.TextContent.Contains("−") && r.TextContent.Contains("$.Checkout.UseLegacyTax"));
        Assert.NotEmpty(layout.FindAll("#df-ig-keys"));
        Assert.NotEmpty(layout.FindAll("#df-ig-array"));

        // Back to Text: the original (unsorted) texts return and the panel goes.
        layout.Find("#df-mode button:first-child").Click();
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#df-semantic")));
        layout.WaitForAssertion(() => Assert.Equal("Change 1 of 3", Text(layout, "#df-pos")));
    }

    [Fact]
    public void Invalid_json_shows_the_callout_and_use_text_mode_leaves_json_mode()
    {
        ToolState.Values[$"{Tool}/left"] = "{ \"a\": 1 }\n";
        ToolState.Values[$"{Tool}/right"] = "{\n  \"a\": \"oops\n}\n";
        ToolState.Values[$"{Tool}/options"] = new DiffViewOptions(JsonMode: true);
        var layout = RenderShell<DiffViewerPage>();

        layout.WaitForAssertion(() => Assert.StartsWith("Right side isn’t valid JSON — line 2, column", Text(layout, "#df-invalid .callout-title")));
        Assert.EndsWith("JSON-aware mode is paused; showing a plain text diff until it parses.", Text(layout, "#df-invalid .muted"));
        Assert.StartsWith("● Right side: JSON parse error 2:", Text(layout, "#df-status"));

        layout.Find("#df-use-text").Click();

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#df-invalid")));
        Assert.Equal("Text", layout.Find("#df-mode .is-on").TextContent.Trim());
    }

    [Fact]
    public void View_toggle_and_collapse_reach_the_diff_editor()
    {
        RestoreSample();
        var layout = RenderRestored();

        layout.Find("#df-view button:last-child").Click();
        layout.WaitForAssertion(() => Assert.Contains(EditorJs.Invocations["updateDiff"], i => Has(i.Arguments[1], "sideBySide", false)));
        Assert.Contains("is-inline", layout.Find(".df-page").ClassName);

        layout.Find("#df-collapse").Change(false);
        layout.WaitForAssertion(() => Assert.Contains(EditorJs.Invocations["updateDiff"], i => Has(i.Arguments[1], "hideUnchanged", false)));
    }

    // updateDiff gets an anonymous object; read one property by name.
    private static bool Has(object? options, string name, object value) =>
        options?.GetType().GetProperty(name)?.GetValue(options) is { } v && v.Equals(value);

    [Fact]
    public async Task Swap_and_clear_can_be_undone()
    {
        RestoreSample();
        var layout = RenderRestored();
        var toasts = Services.GetRequiredService<ToastService>();

        layout.Find("#df-swap").Click();
        layout.WaitForAssertion(() =>
        {
            Assert.Contains("appsettings.Staging.json", Text(layout, "#df-head-left"));
            Assert.Equal("+1−4~4", Text(layout, "#df-stats"));
        });

        layout.Find("#df-clear").Click();
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".df-drop").Count));
        await layout.InvokeAsync(() => toasts.LatestUndoable!.Undo!());
        layout.WaitForAssertion(() => Assert.Contains("appsettings.Staging.json", Text(layout, "#df-head-left")));
    }

    [Fact]
    public async Task Copy_patch_copies_a_unified_diff_with_both_names()
    {
        RestoreSample();
        DiffJs.Setup<bool>("copyText", _ => true).SetResult(true);
        var layout = RenderRestored();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(DiffViewerTool.CopyPatch));

        layout.WaitForAssertion(() =>
        {
            var patch = (string)DiffJs.Invocations["copyText"].Single().Arguments[0]!;
            Assert.StartsWith("--- a/appsettings.json\n+++ b/appsettings.Staging.json\n@@ ", patch);
        });
    }

    [Fact]
    public void Edits_are_saved_with_names_and_options()
    {
        var layout = RenderShell<DiffViewerPage>();
        var create = EditorJs.Invocations["createDiff"].Single();
        var callbacks = ((Microsoft.JSInterop.DotNetObjectReference<EditorCallbacks>)create.Arguments[1]!).Value;

        // The fake diff editor's sides are ids 2 (left) and 3 (right).
        layout.InvokeAsync(() => callbacks.OnEditorChanged(2, "a\n", 2));
        layout.InvokeAsync(() => callbacks.OnEditorChanged(3, "b\n", 2));

        layout.WaitForAssertion(() =>
        {
            Assert.Equal("a\n", ToolState.Values[$"{Tool}/left"]);
            Assert.Equal("b\n", ToolState.Values[$"{Tool}/right"]);
            Assert.Equal(DiffViewerPage.UntitledLeft, ToolState.Values[$"{Tool}/leftName"]);
            Assert.IsType<DiffViewOptions>(ToolState.Values[$"{Tool}/options"]);
        }, _saved);
        layout.WaitForAssertion(() => Assert.Equal("Change 1 of 1", Text(layout, "#df-pos")));
    }

    // ---------- keymap panel ----------

    [Fact]
    public void Keymap_panel_lists_the_Windows_keys()
    {
        var layout = RenderShell<DiffViewerPage>();

        var rows = KeymapRows(layout);

        Assert.Contains(("Next / previous change", "F7 / Shift+F7"), rows);
        Assert.Contains(("Apply change → right", "Ctrl+Shift+→"), rows);
        Assert.Contains(("Open file left / right", "Ctrl+O / Ctrl+Shift+O"), rows);
        Assert.Contains(("Switch focus between sides", "Ctrl+Tab"), rows);
        Assert.Contains(("Delete line", "Ctrl+Y"), rows);
        Assert.Contains(("Go to line", "Ctrl+G"), rows);
    }

    [Fact]
    public void Keymap_panel_lists_the_macOS_keys_on_a_Mac()
    {
        Shell.Platform = KeyPlatform.Mac;
        var layout = RenderShell<DiffViewerPage>();

        var rows = KeymapRows(layout);

        Assert.Contains(("Apply change → right", "⌘⇧→"), rows);
        Assert.Contains(("JSON-aware mode", "⌘⇧J"), rows);
        Assert.Contains(("Switch focus between sides", "⌃⇥"), rows);
        Assert.Contains(("Delete line", "⌘⌫"), rows);
        Assert.Contains(("Extend selection", "⌥↑"), rows);
        Assert.Contains(("Go to line", "⌘L"), rows);
    }

    [Fact]
    public void Keymap_panel_links_to_the_full_shortcut_help()
    {
        var layout = RenderShell<DiffViewerPage>();

        layout.Find("#df-all-shortcuts").Click();

        layout.WaitForAssertion(() => Assert.Equal(ShellOverlay.Shortcuts, Shell.Overlay));
    }

    // Each row's label and its keys as text: "Ctrl+Shift+→" on Windows, "⌘⇧→" on a Mac.
    private List<(string, string)> KeymapRows(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll("#df-keymap .sc-row").Select(row =>
        {
            var label = row.QuerySelector("span")!.TextContent;
            var join = Shell.Platform == KeyPlatform.Mac ? "" : "+";
            var keys = string.Join(" / ", row.QuerySelectorAll(".keys").Select(k => string.Join(join, k.QuerySelectorAll("kbd").Select(kbd => kbd.TextContent))));
            return (label, keys);
        }).ToList();

    // ---------- tool module ----------

    [Fact]
    public void Palette_lists_the_spec_actions_in_order()
    {
        var tool = new DiffViewerTool();

        Assert.Equal(
            ["Next change", "Previous change", "Apply change to the right side", "Apply change to the left side", "Swap sides",
             "Toggle JSON-aware mode", "Toggle ignore whitespace", "Collapse / expand unchanged regions", "Toggle side-by-side / inline",
             "Copy as unified patch", "Open file on the left", "Open file on the right", "Clear both sides (Undo)"],
            tool.Actions.Take(13).Select(a => a.Label));
    }

    [Fact]
    public void Diff_keys_do_not_clash_with_global_shortcuts()
    {
        var global = GlobalActions.All.Where(a => a.Keys is not null)
            .SelectMany(a => a.Keys!.Combos(KeyPlatform.Windows).Concat(a.Keys.Combos(KeyPlatform.Mac))).ToHashSet();
        var mine = new DiffViewerTool().Actions.Where(a => a.Keys is not null)
            .SelectMany(a => a.Keys!.Combos(KeyPlatform.Windows).Concat(a.Keys.Combos(KeyPlatform.Mac)));

        Assert.DoesNotContain(mine, global.Contains);
    }
}
