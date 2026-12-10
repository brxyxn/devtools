using Bunit;
using DevTools.Core.JsonValidator;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.JsonValidator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The JSON Validator page in the full shell, with Monaco and the page's JS faked.</summary>
public class JsonValidatorPageTests : ShellTestContext
{
    private const string Tool = JsonValidatorPage.ToolId;

    private void Restore(string text, string fileName = ValidatorSamples.OrderFileName) =>
        ToolState.Values[$"{Tool}/input"] = new NamedText(text, fileName);

    [Fact]
    public void Empty_state_shows_its_heading_text_and_four_buttons()
    {
        var layout = RenderShell<JsonValidatorPage>();

        var empty = layout.Find(".jv-empty");
        Assert.Equal("Type, paste or drop JSON to validate", empty.QuerySelector("h3")!.TextContent);
        Assert.Contains("Validation runs as you type.", empty.QuerySelector("p")!.TextContent);
        var buttons = empty.QuerySelectorAll(".row-wrap button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(4, buttons.Count);
        Assert.StartsWith("Paste", buttons[0]);
        Assert.Contains("Ctrl", buttons[0]);
        Assert.Equal(["Open file…", "Read clipboard", "Load sample"], buttons[1..]);
        Assert.Empty(layout.FindAll(".jv-side"));
    }

    [Fact]
    public void A_restored_syntax_error_shows_callout_problem_and_badge()
    {
        Restore(ValidatorSamples.Order);

        var layout = RenderShell<JsonValidatorPage>();

        layout.WaitForAssertion(() =>
        {
            Assert.Equal("Invalid JSON — 1 syntax error", layout.Find("#jv-callout .callout-title").TextContent);
            Assert.Contains("1 error", layout.Find("#jv-badge").TextContent);
        });
        Assert.Equal("14:5", layout.Find("#jv-problems .loc").TextContent);
        Assert.Contains("Line 13 ends without a comma after \"EUR\".", layout.Find("#jv-callout").TextContent);
        Assert.NotNull(layout.Find("#jv-fix"));
        Assert.Contains("Restored from last session", layout.Find("#jv-restored").TextContent);
        Assert.Contains("1 error", layout.Find("#jv-status").TextContent);
    }

    [Fact]
    public async Task Clicking_a_problem_moves_the_editor_caret_there()
    {
        Restore(ValidatorSamples.Order);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-problems .jv-problem");

        // Find and click in one dispatcher turn: a late render from the restore can replace the row in between
        // ("no event handler with ID …" under load).
        await layout.InvokeAsync(() => layout.Find("#jv-problems .jv-problem").Click());

        // Wait for the JS call: on a busy machine the click is queued behind the page's own async work, so
        // Click() can return before the handler runs (flaky on the Linux CI container).
        layout.WaitForAssertion(() =>
        {
            var reveal = EditorJs.Invocations["revealLine"].Last();
            Assert.Equal([7, 14, 5], reveal.Arguments.Select(a => (int)a!));
        });
    }

    [Fact]
    public void Valid_json_shows_stats()
    {
        Restore(ValidatorSamples.OrderFixed);

        var layout = RenderShell<JsonValidatorPage>();

        layout.WaitForAssertion(() => Assert.Equal("Valid JSON", layout.Find("#jv-callout .callout-title").TextContent));
        var tiles = layout.FindAll("#jv-stats .jv-stat").Select(t => (t.QuerySelector("b")!.TextContent, t.QuerySelector("span")!.TextContent)).ToList();
        Assert.Equal([("31", "keys"), ("3", "max depth"), ("712 B", "size"), ("1", "array · 3 items")], tiles);
    }

    [Fact]
    public async Task Schema_switch_shows_the_pane_and_is_saved()
    {
        Restore(ValidatorSamples.OrderFixed);
        ToolState.Values[$"{Tool}/schema"] = new NamedText(ValidatorSamples.OrderSchema, ValidatorSamples.SchemaFileName);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-callout");
        Assert.Empty(layout.FindAll("#jv-schema"));

        layout.Find("#jv-schema-toggle").Change(true);

        // Schema validation runs off the circuit; bUnit's default 1 s wait was too short on a loaded machine.
        layout.WaitForAssertion(() => Assert.Contains("2 violations", layout.Find("#jv-schema-badge").TextContent), TimeSpan.FromSeconds(5));
        Assert.Contains("$.items[2].price", layout.Find("#jv-schema").TextContent);
        Assert.Contains("2 schema violations", layout.Find("#jv-status").TextContent);
        await WaitForToolStateAsync<bool>($"{Tool}/schemaEnabled", enabled => enabled);

        layout.Find("#jv-schema-toggle").Change(false);
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#jv-schema")));
    }

    [Fact]
    public async Task Clear_then_undo_restores_the_text_and_name()
    {
        Restore(ValidatorSamples.OrderFixed);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-callout");

        layout.Find("button[aria-label='Clear']").Click();

        layout.WaitForElement(".jv-empty");
        var toasts = Services.GetRequiredService<ToastService>();
        Toast? toast = null;
        layout.WaitForAssertion(() => toast = Assert.Single(toasts.Items, t => t.Undo is not null));
        Assert.Equal("Cleared orders-9f2c41.json (712 B)", toast!.Message);

        await layout.InvokeAsync(() => toasts.UndoAsync(toast.Id));

        layout.WaitForAssertion(() => Assert.Equal("Valid JSON", layout.Find("#jv-callout .callout-title").TextContent));
        Assert.Equal(ValidatorSamples.OrderFileName, layout.Find("#jv-file-name").TextContent);
    }

    [Fact]
    public void Format_clears_the_restored_note()
    {
        Restore(ValidatorSamples.OrderFixed);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-restored");

        layout.Find("button[aria-label='Format']").Click();

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#jv-restored")));
    }

    [Fact]
    public async Task Replacing_the_whole_text_by_hand_forgets_the_file_name()
    {
        Restore(ValidatorSamples.OrderFixed);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-callout");
        Assert.Equal(ValidatorSamples.OrderFileName, layout.Find("#jv-file-name").TextContent);
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

        // What codeEditor.js sends for select all + type: the replace at once, then the debounced text.
        await layout.InvokeAsync(() => callbacks.OnEditorReplaced(7));
        await layout.InvokeAsync(() => callbacks.OnEditorChanged(7, """{"x": 1}""", 8));

        layout.WaitForAssertion(() => Assert.Equal(JsonValidatorPage.UntitledName, layout.Find("#jv-file-name").TextContent));
        Assert.Equal("Valid JSON", layout.Find("#jv-callout .callout-title").TextContent);
    }

    [Fact]
    public async Task A_save_does_not_start_while_the_previous_one_is_still_writing()
    {
        Restore(ValidatorSamples.OrderFixed);
        var layout = RenderShell<JsonValidatorPage>();
        layout.WaitForElement("#jv-callout");
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

        // A slow disk: the first save stops at its third write until the test lets it go.
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<string>();
        var schemaWrites = 0;
        ToolState.BeforeSet = async key =>
        {
            if (key == $"{Tool}/schema" && Interlocked.Increment(ref schemaWrites) == 1)
            {
                held.SetResult();
                await release.Task;
            }

            lock (written)
            {
                written.Add(key[(Tool.Length + 1)..]);
            }
        };

        await layout.InvokeAsync(() => callbacks.OnEditorChanged(7, "[1]", 3));
        await held.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        await layout.InvokeAsync(() => callbacks.OnEditorChanged(7, "[2]", 3));
        // Long enough for the second save's 500 ms wait to end while the first one is still held.
        await Task.Delay(1000, Xunit.TestContext.Current.CancellationToken);
        release.SetResult();

        await WaitForToolStateAsync<NamedText>($"{Tool}/input", input => input.Text == "[2]");
        layout.WaitForAssertion(() => Assert.Equal(8, written.Count), TimeSpan.FromSeconds(5));
        Assert.Equal(
            ["input", "schemaEnabled", "schema", "recentSchemas", "input", "schemaEnabled", "schema", "recentSchemas"],
            written);
    }

    [Fact]
    public void Blocked_clipboard_explains_the_keyboard_paste()
    {
        ValidatorJs.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<JsonValidatorPage>();

        layout.Fire(c => c.FindAll(".jv-empty button").Single(b => b.TextContent.Contains("Read clipboard")), e => e.Click());

        var toast = Assert.Single(Services.GetRequiredService<ToastService>().Items);
        Assert.Equal("The browser blocked clipboard access. Paste with Ctrl+V in the editor instead — that needs no permission.", toast.Message);
    }
}
