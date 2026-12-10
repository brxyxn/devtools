using System.Text.RegularExpressions;
using Bunit;
using DevTools.Core.RegexChecker;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.RegexChecker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The Regex Checker page in the full shell, with Monaco and the page's JS faked.</summary>
public class RegexCheckerPageTests : ShellTestContext
{
    private const string Tool = RegexCheckerPage.ToolId;

    // A run that hits the match timeout takes the timeout itself (100 ms) plus thread-pool scheduling on a busy runner.
    private static readonly TimeSpan _slowRun = TimeSpan.FromSeconds(10);

    // State is saved 500 ms after the last change.
    private static readonly TimeSpan _saved = TimeSpan.FromSeconds(5);

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(string pattern, string text, RegexOptions options = RegexOptions.None, int timeoutMs = 250,
        string replacement = "", bool replaceVisible = true, string? source = null)
    {
        ToolState.Values[$"{Tool}/state"] = new RegexSavedState(pattern, (int)options, timeoutMs, replacement, replaceVisible);
        ToolState.Values[$"{Tool}/text"] = new RegexSavedText(text, source);
    }

    private void RestoreSample() =>
        Restore(RegexSamples.Pattern, RegexSamples.Text, replacement: RegexSamples.Replacement, source: RegexSamples.SourceName);

    private static IRenderedComponent<CodeEditor> PatternEditor(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => e.Instance.SingleLine);

    private static IRenderedComponent<CodeEditor> TextEditor(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => e.Instance.AriaLabel == "Test text");

    private static Task TypePatternAsync(IRenderedComponent<MainLayout> layout, string pattern)
    {
        var editor = PatternEditor(layout);
        return editor.InvokeAsync(() => editor.Instance.ValueChanged.InvokeAsync(pattern));
    }

    private static string Text(IRenderedComponent<MainLayout> layout, string selector) => layout.Find(selector).TextContent.Trim();

    [Fact]
    public void Empty_state_shows_heading_buttons_and_six_snippet_chips()
    {
        var layout = RenderShell<RegexCheckerPage>();

        Assert.Equal("Write a pattern, then add text to test it against", Text(layout, ".rx-empty h3"));
        Assert.Equal("Type or paste test text…", layout.Find(".rx-empty-text").GetAttribute("placeholder"));
        Assert.Equal(["(?<name>…)", @"\d+", @"\b…\b", "(?:…)", "(?=…)", "[^…]"], layout.FindAll(".cheat .chip").Select(c => c.TextContent));
        Assert.Contains("Open file", Text(layout, ".rx-empty .row-wrap"));
        Assert.Equal("Type a pattern, e.g. (?<name>[A-Z]+)-(?<num>\\d+)", PatternEditor(layout).Instance.Placeholder);
        Assert.Equal("not run", Text(layout, "#rx-badge"));
        Assert.Equal("RegexOptions.None", Text(layout, "#rx-options"));
        Assert.Equal("Timeout guard 250 ms", Text(layout, "#rx-guard"));
        Assert.Empty(layout.FindAll("#rx-restored"));
    }

    [Fact]
    public void A_snippet_chip_inserts_into_the_pattern_with_its_placeholder()
    {
        var layout = RenderShell<RegexCheckerPage>();

        layout.Fire(c => c.FindAll(".cheat .chip")[0], e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal([7, "(?<name>${1:…})"], EditorJs.Invocations["insertSnippet"].Single().Arguments));
    }

    [Fact]
    public void Load_sample_shows_five_matches_with_named_group_columns()
    {
        var layout = RenderShell<RegexCheckerPage>();

        layout.Find("#rx-load-sample").Click();

        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));
        Assert.Equal(RegexSamples.Pattern, PatternEditor(layout).Instance.Value);
        Assert.Equal(RegexSamples.Text, TextEditor(layout).Instance.Value);
        Assert.Equal("· git log --oneline", Text(layout, "#rx-source"));
        Assert.Equal(["#", "Match", "Index", "Len", "key $1", "num $2"], layout.FindAll(".rx-table thead th").Select(th => th.TextContent.Trim()));
        var rows = layout.FindAll(".rx-table tbody tr");
        Assert.Equal(5, rows.Count);
        Assert.Equal(["1", "PAY-1423", "8", "8", "PAY", "1423"], rows[0].QuerySelectorAll("td").Select(td => td.TextContent));
        Assert.Equal(["8", "53", "134", "185", "203"], rows.Select(r => r.QuerySelectorAll("td")[2].TextContent));
        Assert.Contains("is-sel", rows[0].ClassName);
        Assert.Equal("1 / 5", Text(layout, "#rx-position"));
        Assert.StartsWith("✓ 5 matches · ", Text(layout, "#rx-status"), StringComparison.Ordinal);
        Assert.Equal("new Regex(@\"\\b(?<key>[A-Z]{2,5})-(?<num>\\d+)\\b\", RegexOptions.None, TimeSpan.FromMilliseconds(250))", Text(layout, "#rx-csharp"));
        Assert.Equal("5 lines · 244 chars", Text(layout, "#rx-stats"));
    }

    [Fact]
    public void Matches_are_highlighted_in_the_text_and_inserted_text_in_the_replace_preview()
    {
        RestoreSample();

        var layout = RenderShell<RegexCheckerPage>();

        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));
        var text = TextEditor(layout).Instance;
        Assert.Equal(new EditorHighlight(1, 9, 17, "rx-m1"), text.Highlights![0]);
        Assert.Equal(new EditorHighlight(1, 9, 12, "rx-g0"), text.Highlights[1]); // key = PAY
        Assert.Equal(new EditorHighlight(1, 13, 17, "rx-g1"), text.Highlights[2]); // num = 1423
        Assert.Equal(new EditorHighlight(2, 9, 15, "rx-m2"), text.Highlights[3]);
        Assert.Equal([new EditorHighlight(1, 9, 17, "rx-sel")], text.FocusHighlights);
        var result = layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance;
        Assert.StartsWith("a3f9c21 [PAY-1423](https://jira.acme.dev/browse/PAY-1423) Fix", result.Value, StringComparison.Ordinal);
        Assert.Equal(5, result.Highlights!.Count);
        Assert.All(result.Highlights, h => Assert.Equal("rx-ins", h.ClassName));
        Assert.Contains("Restored from last session", Text(layout, "#rx-restored"));
    }

    [Fact]
    public async Task F3_and_shift_F3_cycle_matches_and_wrap_around()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("1 / 5", Text(layout, "#rx-position")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.NextMatch));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.NextMatch));

        layout.WaitForAssertion(() => Assert.Equal("3 / 5", Text(layout, "#rx-position")));
        Assert.Contains("is-sel", layout.FindAll(".rx-table tbody tr")[2].ClassName);
        Assert.Equal([new EditorHighlight(4, 9, 17, "rx-sel")], TextEditor(layout).Instance.FocusHighlights);
        Assert.Equal([7, 4, 9, 4, 17], EditorJs.Invocations["revealRange"].Last().Arguments);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.PreviousMatch));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.PreviousMatch));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.PreviousMatch));

        layout.WaitForAssertion(() => Assert.Equal("5 / 5", Text(layout, "#rx-position")));
    }

    [Fact]
    public void Clicking_a_row_selects_that_match()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal(5, layout.FindAll(".rx-table tbody tr").Count));

        layout.Fire(c => c.FindAll(".rx-table tbody tr")[3], e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("4 / 5", Text(layout, "#rx-position")));
    }

    [Fact]
    public async Task A_flag_chip_toggles_aria_pressed_status_options_and_the_CSharp_line()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));
        Assert.Equal("false", layout.Find("#rx-flag-IgnoreCase").GetAttribute("aria-pressed"));

        // Each toggle re-runs the regex and re-renders asynchronously, so a button found before that render is stale
        // ("no event handler with ID …", seen in the v1.9.1 full run). Find and click in one renderer step, and let
        // the first toggle land before the second.
        await layout.InvokeAsync(() => layout.Find("#rx-flag-IgnoreCase").Click());
        layout.WaitForAssertion(() => Assert.Equal("true", layout.Find("#rx-flag-IgnoreCase").GetAttribute("aria-pressed")));
        await layout.InvokeAsync(() => layout.Find("#rx-flag-Multiline").Click());

        layout.WaitForAssertion(() => Assert.Equal("RegexOptions.IgnoreCase | RegexOptions.Multiline", Text(layout, "#rx-options")));
        Assert.Equal("true", layout.Find("#rx-flag-IgnoreCase").GetAttribute("aria-pressed"));
        Assert.Contains("is-on", layout.Find("#rx-flag-Multiline").ClassName);
        Assert.Contains("RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan", Text(layout, "#rx-csharp"));
        Assert.Contains(Toasts.Items, t => t.Message == "IgnoreCase on");
        layout.WaitForAssertion(() => Assert.Equal((int)(RegexOptions.IgnoreCase | RegexOptions.Multiline),
            Assert.IsType<RegexSavedState>(ToolState.Values[$"{Tool}/state"]).Options), _saved);
    }

    [Fact]
    public async Task Flag_shortcuts_toggle_each_option()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));

        foreach (var id in (string[])[RegexCheckerTool.ToggleIgnoreCase, RegexCheckerTool.ToggleMultiline, RegexCheckerTool.ToggleSingleline,
                     RegexCheckerTool.ToggleExplicitCapture, RegexCheckerTool.ToggleIgnorePatternWhitespace, RegexCheckerTool.ToggleRightToLeft])
        {
            await layout.InvokeAsync(() => layout.Instance.OnShortcut(id));
        }

        layout.WaitForAssertion(() => Assert.Equal(
            "RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.ExplicitCapture | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace | RegexOptions.RightToLeft",
            Text(layout, "#rx-options")));
        Assert.All(layout.FindAll(".flags .flag"), f => Assert.Equal("true", f.GetAttribute("aria-pressed")));
    }

    [Fact]
    public async Task A_syntax_error_shows_not_run_the_exact_message_and_no_stale_matches()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));

        await TypePatternAsync(layout, @"^\d+(?<name>[a-z]+");

        layout.WaitForAssertion(() => Assert.Equal("not run", Text(layout, "#rx-badge")));
        Assert.Equal("Syntax error: Unterminated (?<name> group at position 4 — add a closing ).", Text(layout, "#rx-syntax"));
        Assert.Contains("is-invalid", layout.Find("#rx-pattern").ClassName);
        Assert.Equal("✕ Syntax error at position 4", Text(layout, "#rx-status"));
        Assert.Equal("No results — fix the pattern to run it. The last valid pattern’s matches are not shown to avoid confusion.", Text(layout, "#rx-no-results"));
        Assert.Equal("Replace preview runs once the pattern matches.", Text(layout, "#rx-repl-note"));
        Assert.Empty(layout.FindAll(".rx-table"));
        Assert.Empty(TextEditor(layout).Instance.Highlights!);
        var marker = Assert.Single(PatternEditor(layout).Instance.Markers!);
        Assert.Equal((5, 13), (marker.Column, marker.EndColumn)); // "(?<name>" underlined
    }

    [Fact]
    public void A_catastrophic_pattern_shows_the_timeout_callout_and_the_atomic_rewrite_fixes_it()
    {
        Restore(RegexSamples.CatastrophicPattern, RegexSamples.CatastrophicText, timeoutMs: 100);
        var layout = RenderShell<RegexCheckerPage>();

        layout.WaitForAssertion(() => Assert.Equal("timed out", Text(layout, "#rx-badge")), _slowRun);
        Assert.Equal("Match timed out after 100 ms — catastrophic backtracking likely in (a+)+", Text(layout, "#rx-timeout-callout .callout-title"));
        Assert.Equal("Rewrite as (?>a+)+ (atomic)", Text(layout, "#rx-fix-atomic"));
        Assert.Equal("Simplify to a+", Text(layout, "#rx-fix-simplify"));
        Assert.Equal("Try RegexOptions.NonBacktracking", Text(layout, "#rx-fix-nonbacktracking"));
        Assert.Equal("✕ Timed out after 100 ms", Text(layout, "#rx-status"));
        Assert.Equal(MarkerSeverity.Warning, Assert.Single(PatternEditor(layout).Instance.Markers!).Severity);

        layout.Find("#rx-fix-atomic").Click();

        layout.WaitForAssertion(() => Assert.Equal("0 matches", Text(layout, "#rx-badge")), _slowRun);
        Assert.Equal("^(?>a+)+$", PatternEditor(layout).Instance.Value);
        Assert.Equal("No matches", Text(layout, ".rx-table .rx-none"));
    }

    [Fact]
    public void Simplify_and_NonBacktracking_quick_fixes_work_and_the_chip_removes_the_option()
    {
        Restore(RegexSamples.CatastrophicPattern, RegexSamples.CatastrophicText, timeoutMs: 100);
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("timed out", Text(layout, "#rx-badge")), _slowRun);
        // Find and click in one dispatcher turn: the page can re-render between the two (a run finishing), and a
        // button found before that render is gone when its click arrives (UnknownEventHandlerIdException on CI, v1.15.1).

        layout.Fire(c => c.Find("#rx-fix-nonbacktracking"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("0 matches", Text(layout, "#rx-badge")), _slowRun);
        Assert.Equal("RegexOptions.NonBacktracking", Text(layout, "#rx-options"));
        layout.Fire(c => c.Find("#rx-flag-NonBacktracking"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal("timed out", Text(layout, "#rx-badge")), _slowRun);

        layout.Fire(c => c.Find("#rx-fix-simplify"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("0 matches", Text(layout, "#rx-badge")), _slowRun);
        Assert.Equal("^a+$", PatternEditor(layout).Instance.Value);
    }

    [Fact]
    public void Without_a_nested_quantifier_the_timeout_offers_NonBacktracking_and_a_longer_timeout()
    {
        // (a|aa)+ backtracks exponentially too, but is not the (X+)+ shape the hint looks for.
        Restore("^(a|aa)+$", new string('a', 60) + "!", timeoutMs: 100);
        var layout = RenderShell<RegexCheckerPage>();

        layout.WaitForAssertion(() => Assert.Equal("timed out", Text(layout, "#rx-badge")), _slowRun);
        Assert.Equal("Match timed out after 100 ms", Text(layout, "#rx-timeout-callout .callout-title"));
        Assert.Empty(layout.FindAll("#rx-fix-atomic"));

        layout.Find("#rx-fix-timeout").Click();

        layout.WaitForAssertion(() => Assert.Equal("Timeout guard 250 ms", Text(layout, "#rx-guard")));
    }

    [Fact]
    public async Task Alt_R_hides_and_shows_the_replace_panel_and_saves_it()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.ToggleReplace));

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#rx-replace")));
        layout.WaitForAssertion(() => Assert.False(Assert.IsType<RegexSavedState>(ToolState.Values[$"{Tool}/state"]).ReplaceVisible), _saved);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.ToggleReplace));

        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("#rx-replace")));
    }

    [Fact]
    public void Typing_a_replacement_updates_the_preview()
    {
        Restore(@"(\w+)@(\w+)", "ana@example");
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("1 match", Text(layout, "#rx-badge")));

        layout.Find("#rx-replacement").Input("$2:$1");

        layout.WaitForAssertion(() => Assert.Equal("example:ana", layout.FindComponents<CodeEditor>().Single(e => e.Instance.ReadOnly).Instance.Value));
    }

    [Fact]
    public async Task Clear_offers_undo_that_restores_pattern_and_text()
    {
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.Clear));

        layout.WaitForAssertion(() => Assert.Single(layout.FindAll(".rx-empty")));
        Assert.Equal("", PatternEditor(layout).Instance.Value);
        var toast = Toasts.Items.Single(t => t.Message == "Pattern and test text cleared");

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));
        Assert.Equal(RegexSamples.Pattern, PatternEditor(layout).Instance.Value);
        Assert.Equal(RegexSamples.Text, TextEditor(layout).Instance.Value);
    }

    [Fact]
    public async Task Copy_actions_copy_CSharp_CSV_and_the_replace_result()
    {
        RegexJs.Setup<bool>("copyText", _ => true).SetResult(true);
        RestoreSample();
        var layout = RenderShell<RegexCheckerPage>();
        layout.WaitForAssertion(() => Assert.Equal("5 matches", Text(layout, "#rx-badge")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.CopyCSharp));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.CopyCsv));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.CopyResult));

        var copied = RegexJs.Invocations["copyText"].Select(i => (string)i.Arguments[0]!).ToList();
        Assert.StartsWith("new Regex(@\"", copied[0], StringComparison.Ordinal);
        Assert.StartsWith("#,Match,Index,Length,key,num\r\n1,PAY-1423,8,8,PAY,1423\r\n", copied[1], StringComparison.Ordinal);
        Assert.StartsWith("a3f9c21 [PAY-1423]", copied[2], StringComparison.Ordinal);
        Assert.Contains(Toasts.Items, t => t.Message == "Copied C# Regex construction");
        Assert.Contains(Toasts.Items, t => t.Message == "Copied 5 matches as CSV");
        Assert.Contains(Toasts.Items, t => t.Message == "Copied replaced text");
    }

    [Fact]
    public async Task A_blocked_clipboard_shows_the_fallback_toast_and_focuses_the_editor()
    {
        RegexJs.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<RegexCheckerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.Paste));

        Assert.Contains(Toasts.Items, t => t.Message == "Clipboard access was blocked — press Ctrl+V (⌘V on macOS) in the editor instead");
        Assert.NotEmpty(EditorJs.Invocations["focus"]);
    }

    [Fact]
    public async Task An_opened_file_becomes_the_test_text_with_its_name()
    {
        Restore("o", "");
        var layout = RenderShell<RegexCheckerPage>();
        var callbacks = ((DotNetObjectReference<RegexCallbacks>)RegexJs.Invocations["init"].Last().Arguments[0]!).Value;
        RegexJs.Setup<IJSStreamReference>("takeText").SetResult(new StreamReference("foo boo"));

        await layout.InvokeAsync(() => callbacks.OnFileLoaded("notes.txt", 7));

        layout.WaitForAssertion(() => Assert.Equal("4 matches", Text(layout, "#rx-badge")));
        Assert.Equal("· notes.txt", Text(layout, "#rx-source"));
        Assert.Contains(Toasts.Items, t => t.Message == "Opened notes.txt");
    }

    [Fact]
    public void Text_over_one_megabyte_is_not_saved_and_the_restore_says_so()
    {
        ToolState.Values[$"{Tool}/state"] = new RegexSavedState("a");
        ToolState.Values[$"{Tool}/text"] = new RegexSavedText("", "big.log", 3_355_443);

        var layout = RenderShell<RegexCheckerPage>();

        Assert.Equal("Restored pattern · last test text (3.2 MB) was too large to keep", Text(layout, "#rx-restored"));
    }

    [Fact]
    public async Task Change_timeout_focuses_the_select_and_picking_one_changes_the_guard()
    {
        var layout = RenderShell<RegexCheckerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(RegexCheckerTool.ChangeTimeout));
        Assert.Equal(["rx-timeout"], RegexJs.Invocations["focusId"].Single().Arguments);

        layout.Find("#rx-timeout").Click();
        layout.Fire(c => c.FindAll(".combo-option").Single(o => o.TextContent.Trim() == "1 s"), e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("Timeout guard 1 s", Text(layout, "#rx-guard")));
        Assert.Contains("TimeSpan.FromSeconds(1)", Text(layout, "#rx-csharp"));
    }

    [Fact]
    public void Every_palette_action_is_registered_with_the_spec_labels_and_keys()
    {
        var tool = new RegexCheckerTool();

        Assert.Equal(
        [
            "Focus pattern", "Next match", "Previous match", "Toggle IgnoreCase", "Toggle Multiline", "Toggle Singleline",
            "Toggle ExplicitCapture", "Toggle IgnorePatternWhitespace", "Toggle RightToLeft", "Toggle replace preview",
            "Copy as C# (new Regex(…))", "Copy matches as CSV", "Copy replace result", "Open test text from file…",
            "Paste test text from clipboard", "Change match timeout…", "Clear pattern and text",
        ], tool.Actions.Select(a => a.Label));
        Assert.Equal(["Alt+P", "F3", "Shift+F3", "Alt+I", "Alt+M", "Alt+S", "Alt+N", "Alt+X", null, "Alt+R", "Mod+Shift+C", null, null, "Mod+O", "Mod+Shift+V", null, null],
            tool.Actions.Select(a => a.Keys?.Windows));
        Assert.All(tool.Actions.Where(a => a.Keys is not null), a => Assert.True(a.InTextFields));
    }

    /// <summary>What <c>takeText</c> returns: the bytes of a string, as a stream.</summary>
    private sealed class StreamReference(string text) : IJSStreamReference
    {
        public long Length => System.Text.Encoding.UTF8.GetByteCount(text);

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
