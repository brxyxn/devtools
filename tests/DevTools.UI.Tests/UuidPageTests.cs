using Bunit;
using DevTools.Core.Shell;
using DevTools.Core.Uuid;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Uuid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The UUID Generator page in the full shell, with the page's JS faked.</summary>
public class UuidPageTests : ShellTestContext
{
    private const string Tool = UuidPage.ToolId;
    private const string MockupV7 = "01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03";

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(UuidOptions options, string[]? list = null, string? decode = null)
    {
        ToolState.Values[$"{Tool}/options"] = options;
        if (list is not null)
        {
            ToolState.Values[$"{Tool}/list"] = list;
        }

        if (decode is not null)
        {
            ToolState.Values[$"{Tool}/decodeInput"] = decode;
        }
    }

    private static string[] V7List(int count) =>
        [.. Assert.IsType<GenerateResult.Ok>(UuidGenerator.Generate(UuidVersion.V7, count, TimeProvider.System)).Values.Select(v => v.ToString())];

    private static string Row(IRenderedComponent<MainLayout> layout, int index) =>
        layout.FindAll("#uu-list .uu-row .v")[index].TextContent;

    private static string On(IRenderedComponent<MainLayout> layout, string segment) =>
        layout.Find($"#{segment} button.is-on").TextContent.Trim();

    private UuidCallbacks PageCallbacks() =>
        ((DotNetObjectReference<UuidCallbacks>)UuidJs.Invocations["init"].Last().Arguments[0]!).Value;

    [Fact]
    public void Empty_state_shows_its_text_buttons_and_the_decode_hint()
    {
        var layout = RenderShell<UuidPage>();

        Assert.Equal("No UUIDs yet", layout.Find("#uu-empty h3").TextContent);
        Assert.Equal("Pick v4 (random) or v7 (sortable by creation time — good for database keys), set a count, and generate.",
            layout.Find("#uu-empty p").TextContent);
        Assert.Equal("Generate", layout.Find("#uu-empty-generate").TextContent.Trim());
        Assert.Contains("btn-primary", layout.Find("#uu-empty-generate").ClassName);
        Assert.StartsWith("Generate 25", layout.Find("#uu-empty-many").TextContent.Trim());
        Assert.Contains("Ctrl", layout.Find("#uu-empty-many").TextContent);
        Assert.DoesNotContain("btn-primary", layout.Find("#uu-empty-many").ClassName);
        Assert.Equal(UuidText.EmptyDecode, layout.Find("#uu-decode-empty").TextContent);
        Assert.Equal("Paste or type a UUID, {…}, \"…\" or Guid.Parse(\"…\")", layout.Find("#uu-decode").GetAttribute("placeholder"));
        Assert.Equal("v7 · time-ordered", On(layout, "uu-version"));
        Assert.Equal("25", layout.Find("#uu-count").GetAttribute("value"));
        Assert.Contains("Options saved automatically", layout.Find(".statusbar").TextContent);
        Assert.Empty(layout.FindAll("#uu-restored"));
        Assert.Empty(layout.FindAll("#uu-status"));
    }

    [Fact]
    public void Generate_fills_the_list_head_status_and_toast_and_saves_the_list()
    {
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-generate").Click();

        layout.WaitForAssertion(() => Assert.Equal("25 × v7", layout.Find("#uu-list-title").TextContent));
        Assert.Equal("25 generated · v7 · sorted by time", layout.Find("#uu-status").TextContent);
        Assert.Contains(Toasts.Items, t => t.Message == "Generated 25 UUIDs");
        Assert.Equal(25, layout.FindAll("#uu-list .uu-row").Count);
        Assert.Equal("1", layout.Find("#uu-list .uu-row .n").TextContent);
        Assert.Equal('7', Row(layout, 0)[14]);
        Assert.Equal(Row(layout, 0)[..13], layout.Find("#uu-list .uu-row .v .ts").TextContent); // timestamp coloured
        layout.WaitForAssertion(() => Assert.Equal(25, Assert.IsType<string[]>(ToolState.Values[$"{Tool}/list"]).Length));
        var rows = Enumerable.Range(0, 25).Select(i => Row(layout, i)).ToList();
        Assert.Equal(rows.Order(StringComparer.Ordinal), rows); // ascending
    }

    [Fact]
    public void Empty_state_buttons_generate_one_or_the_count()
    {
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-empty-many").Click();
        layout.WaitForAssertion(() => Assert.Equal("25 × v7", layout.Find("#uu-list-title").TextContent));

        layout.Find("#uu-clear").Click();
        layout.WaitForAssertion(() => Assert.Equal("No UUIDs yet", layout.Find("#uu-empty h3").TextContent));
        layout.Find("#uu-empty-generate").Click();

        layout.WaitForAssertion(() => Assert.Equal("1 × v7", layout.Find("#uu-list-title").TextContent));
        Assert.Equal("1", layout.Find("#uu-count").GetAttribute("value"));
        Assert.Contains(Toasts.Items, t => t.Message == "Generated 1 UUID");

        // With Count at 1 both buttons would do the same: only "Generate" is shown.
        layout.Find("#uu-clear").Click();
        layout.WaitForAssertion(() => Assert.Equal("Generate", layout.Find("#uu-empty-generate").TextContent.Trim()));
        Assert.Empty(layout.FindAll("#uu-empty-many"));
    }

    [Fact]
    public void Version_segment_regenerates_and_updates_the_list_head()
    {
        var list = V7List(25);
        Restore(new UuidOptions(Count: 25), list);
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.Equal("25 × v7", layout.Find("#uu-list-title").TextContent));
        Assert.Equal(list[0], Row(layout, 0));

        layout.Fire(c => c.FindAll("#uu-version button")[0], e => e.Click());

        layout.WaitForAssertion(() => Assert.Equal("25 × v4", layout.Find("#uu-list-title").TextContent));
        Assert.Equal("v4 · random", On(layout, "uu-version"));
        Assert.Equal("25 generated · v4", layout.Find("#uu-status").TextContent);
        Assert.Equal('4', Row(layout, 0)[14]);
        Assert.Empty(layout.FindAll("#uu-list .uu-row .v .ts")); // v4 has no timestamp
        layout.WaitForAssertion(() => Assert.Equal("v4", Assert.IsType<UuidOptions>(ToolState.Values[$"{Tool}/options"]).Version));
    }

    [Fact]
    public void Toggling_hyphens_and_case_and_wrap_reformats_rows_without_regenerating()
    {
        var list = V7List(3);
        Restore(new UuidOptions(), list);
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.Equal(list[0], Row(layout, 0)));

        layout.Find("#uu-hyphens").Change(false);
        layout.WaitForAssertion(() => Assert.Equal(list[0].Replace("-", "", StringComparison.Ordinal), Row(layout, 0)));

        layout.Fire(c => c.FindAll("#uu-case button")[1], e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal(list[1].Replace("-", "", StringComparison.Ordinal).ToUpperInvariant(), Row(layout, 1)));

        layout.Fire(c => c.FindAll("#uu-wrap button").Single(b => b.TextContent == "Guid.Parse"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal($"Guid.Parse(\"{list[2].Replace("-", "", StringComparison.Ordinal).ToUpperInvariant()}\")", Row(layout, 2)));
        Assert.Equal("3 × v7", layout.Find("#uu-list-title").TextContent);
        layout.WaitForAssertion(() => Assert.Equal(new UuidOptions("v7", UuidOptions.DefaultCount, true, false, "guid-parse"), ToolState.Values[$"{Tool}/options"]));
        Assert.Equal(list, (string[])ToolState.Values[$"{Tool}/list"]!); // same values
    }

    [Fact]
    public void Count_out_of_range_disables_generate_with_the_message()
    {
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-count").Input("0");

        layout.WaitForAssertion(() => Assert.Equal(UuidText.CountError, layout.Find("#uu-count-error").TextContent));
        Assert.True(layout.Find("#uu-generate").HasAttribute("disabled"));
        Assert.Contains("is-invalid", layout.Find("#uu-count").ClassName);

        Assert.Empty(layout.FindAll("#uu-empty-many")); // no count to generate
        Assert.False(layout.Find("#uu-empty-generate").HasAttribute("disabled")); // one UUID is always possible

        layout.Find("#uu-count").Input("10001");
        layout.WaitForAssertion(() => Assert.True(layout.Find("#uu-generate").HasAttribute("disabled")));

        layout.Find("#uu-count").Change("40");
        layout.WaitForAssertion(() => Assert.Equal("40 × v7", layout.Find("#uu-list-title").TextContent)); // committing a count regenerates
        Assert.False(layout.Find("#uu-generate").HasAttribute("disabled"));
        Assert.Empty(layout.FindAll("#uu-count-error"));
    }

    [Fact]
    public void Decode_error_renders_the_exact_callout_status_and_squiggle()
    {
        Restore(new UuidOptions(), V7List(5));
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-decode").Input("01a23621-3b14-gc4e-9a1f-5d2e8b7c6a0");

        layout.WaitForAssertion(() => Assert.Equal("Not a valid UUID", layout.Find("#uu-callout .callout-title").TextContent));
        Assert.Equal("Character 15 “g” is not a hex digit, and the value has 31 hex digits — a UUID needs 32 (8-4-4-4-12).",
            layout.Find("#uu-callout-body").TextContent);
        Assert.Equal("g", layout.Find("#uu-echo .squiggle").TextContent);
        Assert.Equal("01a23621-3b14-gc4e-9a1f-5d2e8b7c6a0", layout.Find("#uu-echo").TextContent.Trim());
        Assert.Equal("✕ Decode input is not a UUID", layout.Find("#uu-status").TextContent);
        Assert.Contains("is-invalid", layout.Find("#uu-decode-group").ClassName);
        Assert.Equal(5, layout.FindAll("#uu-list .uu-row").Count); // list still shown
    }

    [Fact]
    public void Decode_the_mockup_v7_shows_every_row_and_the_layout_bar()
    {
        Restore(new UuidOptions(), decode: MockupV7);

        var layout = RenderShell<UuidPage>();

        layout.WaitForAssertion(() => Assert.Equal("Valid UUID", layout.Find("#uu-valid").TextContent));
        Assert.Equal("Version 7 · Unix time + random", layout.Find("#uu-version-badge").TextContent);
        Assert.Equal("2026-12-02 09:41:17.204 UTC", layout.Find("#uu-utc").TextContent);
        Assert.Equal("09:41:17.204 local (UTC) · in 41 minutes", layout.Find("#uu-local").TextContent); // the test clock is 09:00 UTC
        Assert.Equal("1796204477204 · 0x01a236213b14", layout.Find("#uu-unix").TextContent);
        Assert.Equal("7 (bits 48–51 = 0111)", layout.Find("#uu-ver").TextContent);
        Assert.Equal("RFC 9562 (10xx · 0x9)", layout.Find("#uu-variant").TextContent);
        Assert.Equal("rand_a c4e · rand_b a1f5d2e8b7c6a03", layout.Find("#uu-random").TextContent);
        Assert.Equal(["01a23621-3b14", "7", "c4e-", "9", "a1f-5d2e8b7c6a03"], layout.FindAll("#uu-bits span").Select(s => s.TextContent));
        Assert.Equal("t", layout.Find("#uu-bits span").ClassName);
        Assert.Equal("48-bit ms timestamp version variant random", string.Join(' ', layout.FindAll("#uu-legend span").Select(s => s.TextContent)));
        Assert.Equal(UuidPage.RestoredText, layout.Find("#uu-restored").TextContent);
    }

    [Fact]
    public void Decode_v4_nil_and_wrapped_forms()
    {
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-decode").Input("Guid.Parse(\"ffffffff-ffff-4fff-bfff-ffffffffffff\")");
        layout.WaitForAssertion(() => Assert.Equal("Version 4 · random", layout.Find("#uu-version-badge").TextContent));
        Assert.Empty(layout.FindAll("#uu-utc"));
        Assert.Equal("3" + new string('f', 30) + " (122 bits)", layout.Find("#uu-random").TextContent);
        Assert.Null(layout.Find("#uu-bits span").GetAttribute("class")); // no timestamp for v4

        layout.Find("#uu-decode").Input("{00000000-0000-0000-0000-000000000000}");
        layout.WaitForAssertion(() => Assert.Equal("Nil UUID", layout.Find("#uu-version-badge").TextContent));
        Assert.Empty(layout.FindAll("#uu-ver"));

        layout.Find("#uu-decode").Input("   ");
        layout.WaitForAssertion(() => Assert.Equal(UuidText.EmptyDecode, layout.Find("#uu-decode-empty").TextContent));
    }

    [Fact]
    public async Task Clear_list_offers_undo_that_restores_it()
    {
        var list = V7List(10);
        Restore(new UuidOptions(), list);
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.Equal("10 × v7", layout.Find("#uu-list-title").TextContent));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(UuidTool.Clear));

        layout.WaitForAssertion(() => Assert.Equal("No UUIDs yet", layout.Find("#uu-empty h3").TextContent));
        Toast toast = default!;
        layout.WaitForAssertion(() => toast = Assert.Single(Toasts.Items, t => t.Undo is not null));
        Assert.Equal("List cleared", toast.Message);
        layout.WaitForAssertion(() => Assert.Empty((string[])ToolState.Values[$"{Tool}/list"]!));

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForAssertion(() => Assert.Equal("10 × v7", layout.Find("#uu-list-title").TextContent));
        Assert.Equal(list[0], Row(layout, 0));
        layout.WaitForAssertion(() => Assert.Equal(list, (string[])ToolState.Values[$"{Tool}/list"]!));
    }

    [Fact]
    public async Task Copy_all_copy_first_and_row_copy_use_the_format_and_separator()
    {
        UuidJs.Setup<bool>("copyText", _ => true).SetResult(true);
        var list = V7List(2);
        Restore(new UuidOptions(Wrap: "quoted", Separator: "json-array"), list);
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.Equal("2 × v7", layout.Find("#uu-list-title").TextContent));

        layout.Find("#uu-copy-all").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied 2 UUIDs (as JSON array)"));
        Assert.Equal($"[\"{list[0]}\",\"{list[1]}\"]", UuidJs.Invocations["copyText"].Last().Arguments[0]);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(UuidTool.CopyFirst));
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied 1 UUID"));
        Assert.Equal($"\"{list[0]}\"", UuidJs.Invocations["copyText"].Last().Arguments[0]);

        layout.Fire(c => c.FindAll("#uu-list .uu-row .icon-btn")[1], e => e.Click());
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == $"Copied \"{list[1]}\""));
    }

    [Fact]
    public void Download_names_the_file_and_joins_with_the_separator()
    {
        UuidJs.Setup<string>("download", _ => true).SetResult("downloaded");
        var list = V7List(25);
        Restore(new UuidOptions(Separator: "comma"), list);
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.Equal("25 × v7", layout.Find("#uu-list-title").TextContent));

        layout.Find("#uu-download").Click();

        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Saved uuids-v7-25.txt"));
        var download = UuidJs.Invocations["download"].Single();
        Assert.Equal("uuids-v7-25.txt", download.Arguments[0]);
        Assert.Equal(string.Join(',', list), download.Arguments[1]);
        Assert.Equal(false, download.Arguments[2]); // a browser tab downloads; only the desktop window asks where
    }

    [Fact]
    public void Clipboard_blocked_shows_the_fallback_toast()
    {
        UuidJs.Setup<string?>("readClipboard").SetResult(null);
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-paste").Click();

        layout.WaitForAssertion(() => Assert.Equal(UuidPage.ClipboardBlocked, Assert.Single(Toasts.Items).Message));
        Assert.Equal("Clipboard access was blocked — press Ctrl+V (⌘V on macOS) in the field instead", UuidPage.ClipboardBlocked);
    }

    [Fact]
    public void Clipboard_text_is_decoded()
    {
        UuidJs.Setup<string?>("readClipboard").SetResult($"  {MockupV7}\n{Guid.NewGuid()}\n");
        var layout = RenderShell<UuidPage>();

        layout.Find("#uu-clipboard").Click();

        layout.WaitForAssertion(() => Assert.Equal("2026-12-02 09:41:17.204 UTC", layout.Find("#uu-utc").TextContent));
        Assert.Equal(MockupV7, layout.Find("#uu-decode").GetAttribute("value"));
        layout.WaitForAssertion(() => Assert.Equal(MockupV7, ToolState.Values[$"{Tool}/decodeInput"]));
    }

    [Fact]
    public async Task A_dropped_csv_shows_the_valid_and_invalid_summary()
    {
        var csv = $"id\n{MockupV7}\nnope\n{Guid.NewGuid()}\n";
        UuidJs.Setup<IJSStreamReference>("takeBytes").SetResult(new FakeStream(System.Text.Encoding.UTF8.GetBytes(csv)));
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.NotEmpty(UuidJs.Invocations["init"]));

        await layout.InvokeAsync(() => PageCallbacks().OnFileDropped("ids.csv", csv.Length));

        layout.WaitForAssertion(() => Assert.Equal("2 valid · 1 invalid", layout.Find("#uu-bulk-summary").TextContent));
        Assert.Equal("Line 3: nope — Character 1 “n” is not a hex digit, Character 2 “o” is not a hex digit, Character 3 “p” is not a hex digit, and the value has 4 hex digits — a UUID needs 32 (8-4-4-4-12).",
            layout.Find("#uu-bulk-list li").TextContent);
        Assert.Contains(Toasts.Items, t => t.Message == "Validated ids.csv: 2 valid · 1 invalid");

        // Typing in the field goes back to single decode.
        layout.Find("#uu-decode").Input(MockupV7);
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("#uu-bulk")));
    }

    [Fact]
    public async Task Rejected_files_explain_why()
    {
        var layout = RenderShell<UuidPage>();
        layout.WaitForAssertion(() => Assert.NotEmpty(UuidJs.Invocations["init"]));

        await layout.InvokeAsync(() => PageCallbacks().OnFileRejected("big.txt", 9_000_000, "size"));
        await layout.InvokeAsync(() => PageCallbacks().OnFileRejected("photo.png", 1000, "type"));

        layout.WaitForAssertion(() => Assert.Equal(2, Toasts.Items.Count));
        Assert.Equal("big.txt is larger than 5 MB — split it to validate it", Toasts.Items[0].Message);
        Assert.Equal("photo.png is not a .txt or .csv — drop a list of UUIDs, one per line or cell", Toasts.Items[1].Message);
    }

    [Fact]
    public void Restored_options_list_and_decode_input_come_back()
    {
        var list = V7List(4);
        Restore(new UuidOptions("v7", 4, Upper: true, Hyphens: true, Wrap: "braces", Separator: "comma-quoted"), list, "not a uuid");

        var layout = RenderShell<UuidPage>();

        layout.WaitForAssertion(() => Assert.Equal("4 × v7", layout.Find("#uu-list-title").TextContent));
        Assert.Equal(UuidPage.RestoredText, layout.Find("#uu-restored").TextContent);
        Assert.Equal("4", layout.Find("#uu-count").GetAttribute("value"));
        Assert.Equal("UPPERCASE", On(layout, "uu-case"));
        Assert.Equal("{ }", On(layout, "uu-wrap"));
        Assert.Contains("Comma + quotes", layout.Find("#uu-separator").TextContent);
        Assert.Equal("{" + list[0].ToUpperInvariant() + "}", Row(layout, 0));
        Assert.Equal("not a uuid", layout.Find("#uu-decode").GetAttribute("value"));
        Assert.Equal("Not a valid UUID", layout.Find("#uu-callout .callout-title").TextContent);
    }

    [Fact]
    public void Tool_lists_the_spec_palette_actions_and_shortcuts()
    {
        var tool = new UuidTool();

        Assert.Equal(["Generate UUIDs", "Copy all UUIDs", "Copy first UUID", "Use version 4 (random)", "Use version 7 (time-ordered)",
            "Toggle UPPERCASE", "Toggle hyphens", "Download list as .txt", "Decode UUID from clipboard", "Clear generated list"],
            tool.Actions.Select(a => a.Label));
        Assert.True(tool.Actions.Single(a => a.Id == UuidTool.Clear).Undoable);
        Assert.Equal("Ctrl+Shift+1", UuidTool.CopyFirstKeys.ToDisplayString(KeyPlatform.Windows));
        Assert.Equal("⌘⇧1", UuidTool.CopyFirstKeys.ToDisplayString(KeyPlatform.Mac));
        Assert.Equal("⌘↵", UuidTool.GenerateKeys.ToDisplayString(KeyPlatform.Mac));
        Assert.Equal(["Generate", "Copy all", "Copy first", "Download .txt", "Decode from clipboard"],
            Assert.Single(tool.Shortcuts).Rows.Select(r => r.Label));
    }

    [Fact]
    public void Local_line_shows_the_offset_and_relative_time()
    {
        var utc = new DateTime(2026, 12, 2, 9, 41, 17, 204, DateTimeKind.Utc);
        var plusOne = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "Test +1", "Test +1");
        var clock = new DevTools.Tests.Shared.FakeClock(new DateTimeOffset(2026, 12, 2, 9, 44, 18, TimeSpan.Zero), plusOne);

        Assert.Equal("10:41:17.204 local (UTC+01:00) · 3 minutes ago", UuidTimeText.LocalLine(utc, clock));
        Assert.Equal("just now", UuidTimeText.Ago(utc, utc.AddSeconds(2)));
        Assert.Equal("1 hour ago", UuidTimeText.Ago(utc, utc.AddMinutes(61)));
        Assert.Equal("in 2 days", UuidTimeText.Ago(utc, utc.AddDays(-2)));
        Assert.Equal("4 years ago", UuidTimeText.Ago(new DateTime(2022, 2, 22, 19, 22, 22, DateTimeKind.Utc), utc));
    }

    /// <summary>A dropped file's bytes held by the fake browser, read the way the page reads them.</summary>
    private sealed class FakeStream(byte[] bytes) : IJSStreamReference
    {
        public long Length => bytes.Length;

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(bytes));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
