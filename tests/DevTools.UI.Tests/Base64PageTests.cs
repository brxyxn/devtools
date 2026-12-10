using System.Text;
using Bunit;
using DevTools.Core.Base64;
using DevTools.Core.Shell;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Base64;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>The Base64 page in the full shell, with Monaco and the page's JS faked.</summary>
public class Base64PageTests : ShellTestContext
{
    private const string Tool = Base64Page.ToolId;

    // The smallest thing the sniffer accepts as a PNG: signature, then an IHDR chunk saying 1 × 1 RGBA.
    private static readonly byte[] _png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0, 0, 0, 0,
    ];

    private ToastService Toasts => Services.GetRequiredService<ToastService>();

    private void Restore(string text, string mode = "decode", string? sourceName = null) =>
        Restore(new Base64Options(mode), new Base64Input(text, sourceName));

    private void Restore(Base64Options options, Base64Input input)
    {
        ToolState.Values[$"{Tool}/options"] = options;
        ToolState.Values[$"{Tool}/input"] = input;
    }

    private static CodeEditor Input(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().First(e => e.Instance.AriaLabel == "Input").Instance;

    // The read-only editor on the output side (encoded text, or decoded text).
    private static string Output(IRenderedComponent<MainLayout> layout) =>
        layout.FindComponents<CodeEditor>().Single(e => e.Instance.AriaLabel != "Input").Instance.Value ?? "";

    private static string On(IRenderedComponent<MainLayout> layout, string segment) =>
        layout.Find($"#{segment} button.is-on").TextContent.Trim();

    private EditorCallbacks InputCallbacks() =>
        ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].First().Arguments[1]!).Value;

    private Base64Callbacks PageCallbacks() =>
        ((DotNetObjectReference<Base64Callbacks>)Base64Js.Invocations["init"].Last().Arguments[0]!).Value;

    private Task TypeAsync(IRenderedComponent<MainLayout> layout, string text) =>
        layout.InvokeAsync(() => InputCallbacks().OnEditorChanged(7, text, text.Length));

    // What base64.js hands to .NET when a file was opened or text was read from the clipboard.
    private void Pending(byte[] bytes) => Base64Js.Setup<IJSStreamReference>("takeBytes").SetResult(new FakeStream(bytes));

    [Fact]
    public void Empty_state_shows_its_heading_text_and_three_buttons()
    {
        var layout = RenderShell<Base64Page>();

        Assert.Contains("is-empty", layout.Find(".b64-page").ClassName);
        Assert.Equal("Type, paste or drop something to encode or decode", layout.Find(".b64-empty-top h3").TextContent);
        Assert.Equal("Paste Base64 (standard or base64url, with or without a data: prefix) to decode it, or drop any file — PDF, image, zip, anything — to encode it.",
            layout.Find(".b64-empty-top p").TextContent);
        Assert.Equal("Start typing text or Base64 here…", layout.Find(".b64-placeholder").TextContent);
        var buttons = layout.FindAll(".b64-empty-bottom button").Select(b => b.TextContent.Trim()).ToList();
        Assert.StartsWith("Open file", buttons[0]);
        Assert.Contains("Ctrl", buttons[0]);
        Assert.Equal(["Paste from clipboard", "Try a sample"], buttons[1..]);
        Assert.Contains("or drag a file anywhere onto this page", layout.Find(".b64-empty-bottom").TextContent);
        Assert.Contains("Runs locally · nothing is uploaded", layout.Find(".statusbar").TextContent);
        Assert.Empty(layout.FindAll("#b64-status"));
        Assert.Contains("Ctrl", layout.Find("#b64-run").TextContent);
    }

    [Fact]
    public void Segments_and_switches_reflect_the_saved_options()
    {
        Restore(new Base64Options("encode", "text", Base64Url: true, "utf-16le", Wrap76: true), new Base64Input("hello"));

        var layout = RenderShell<Base64Page>();

        layout.WaitForElement("#b64-sizes");
        Assert.Equal("Encode", On(layout, "b64-mode"));
        Assert.Equal("Text", On(layout, "b64-kind"));
        Assert.True(layout.Find("#b64-url").HasAttribute("checked"));
        Assert.True(layout.Find("#b64-wrap").HasAttribute("checked"));
        Assert.Contains("UTF-16 LE", layout.Find("#b64-encoding").TextContent);
        Assert.Equal("aABlAGwAbABvAA", Output(layout)); // UTF-16 LE bytes, base64url, no padding
        Assert.Equal("Input · Text", layout.Find("#b64-input-title").TextContent);
        Assert.Equal(Base64Page.RestoredText, layout.Find("#b64-restored").TextContent);
    }

    [Fact]
    public void A_restored_pdf_shows_its_type_pages_name_extension_and_sizes()
    {
        Restore(Base64Samples.InvoiceBase64, sourceName: Base64Samples.InvoiceFileName);
        ToolState.Values[$"{Tool}/options"] = new Base64Options("decode", FileName: "invoice_INV-2026-1187");
        Base64Js.Setup<string?>("setOutput", _ => true).SetResult("blob:http://localhost/pdf");

        var layout = RenderShell<Base64Page>();

        layout.WaitForElement("#b64-sizes");
        Assert.Equal("Decode", On(layout, "b64-mode"));
        Assert.Equal("File", On(layout, "b64-kind")); // picked from the content, not from the saved "text"
        Assert.Equal("Input · Base64", layout.Find("#b64-input-title").TextContent);
        Assert.Equal("Valid Base64", layout.Find("#b64-badge").TextContent);
        Assert.Equal("%PDF-1.7 → application/pdf", layout.Find("#b64-chip").TextContent);
        Assert.Equal(Base64Samples.InvoiceFileName, layout.Find("#b64-source").TextContent);
        Assert.Equal("Standard alphabet · no padding", layout.Find("#b64-alphabet-in").TextContent); // its length needs no =
        Assert.Equal(Base64Text.Chars(Base64Samples.InvoiceBase64.Length), layout.Find("#b64-chars").TextContent);
        Assert.Equal("Output · Preview", layout.Find("#b64-out-title").TextContent);
        Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent);
        Assert.Equal("Preview", On(layout, "b64-view"));
        Assert.Equal("invoice_INV-2026-1187", layout.Find("#b64-file-name").GetAttribute("value"));
        Assert.Equal(".pdf", layout.Find("#b64-ext").TextContent);
        Assert.Equal("extension detected from %PDF header", layout.Find("#b64-ext-reason").TextContent);
        var bytes = Base64Samples.InvoicePdf.Length;
        Assert.Contains($"Output {ByteSize.Format(bytes)} ({ByteSize.Thousands(bytes)} bytes)", layout.Find("#b64-sizes").TextContent);
        Assert.Contains("Ratio 0.7", layout.Find("#b64-sizes").TextContent);
        Assert.StartsWith("✓ Decoded in ", layout.Find("#b64-status").TextContent);
        Assert.Equal(Base64Page.RestoredText, layout.Find("#b64-restored").TextContent);
        // The preview's bytes were sent to the browser as a stream, with the sniffed type.
        layout.WaitForAssertion(() => Assert.Equal("application/pdf", Base64Js.Invocations["setOutput"].Last().Arguments[1]));
        Assert.Equal("blob:http://localhost/pdf", layout.WaitForElement("#b64-pdf").GetAttribute("src"));
    }

    [Fact]
    public void A_pdf_is_not_put_in_a_frame_when_the_browser_cannot_show_pdfs()
    {
        // Without a PDF viewer (headless Chromium, or Chrome set to "Download PDFs") a frame pointing at the PDF
        // downloads it under the blob's GUID instead of showing it: the page shows "No preview" instead.
        Base64Js.Setup<bool>("init", _ => true).SetResult(false);
        Restore(Base64Samples.InvoiceBase64, sourceName: Base64Samples.InvoiceFileName);

        var layout = RenderShell<Base64Page>();

        layout.WaitForAssertion(() => Assert.Contains("No preview for application/pdf", layout.Find("#b64-nopreview").TextContent));
        Assert.Empty(layout.FindAll("#b64-pdf"));
        Assert.Empty(Base64Js.Invocations["setOutput"]); // no blob is made for a preview that cannot be shown
        Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent);
    }

    [Fact]
    public void Hex_and_text_views_show_the_decoded_bytes()
    {
        Restore(Base64Samples.InvoiceBase64);
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        layout.Fire(c => c.FindAll("#b64-view button").Single(b => b.TextContent == "Hex"), e => e.Click());
        layout.WaitForAssertion(() => Assert.StartsWith("00000000  25 50 44 46 2d 31 2e 37  0a 25 e2 e3 cf d3 0a 31  |%PDF-1.7.%.....1|", layout.Find("#b64-hex").TextContent));
        Assert.Equal("Output · Hex", layout.Find("#b64-out-title").TextContent);

        layout.Fire(c => c.FindAll("#b64-view button").Single(b => b.TextContent == "Text"), e => e.Click());
        layout.WaitForAssertion(() => Assert.StartsWith("%PDF-1.7\n%", layout.Find("#b64-text").TextContent));

        // Shown as Text although the bytes are not text: hex, with the reason.
        layout.Fire(c => c.FindAll("#b64-kind button").Single(b => b.TextContent.Trim() == "Text"), e => e.Click());
        layout.WaitForAssertion(() => Assert.Equal("Not valid UTF-8 — showing hex", layout.Find("#b64-not-text").TextContent));
        Assert.NotNull(layout.Find("#b64-hex"));
    }

    [Fact]
    public async Task Typing_valid_base64_in_the_empty_state_picks_decode()
    {
        var layout = RenderShell<Base64Page>();
        Assert.Equal("Encode", On(layout, "b64-mode"));

        await TypeAsync(layout, "aGVsbG8gd29ybGQ=");

        layout.WaitForAssertion(() => Assert.Equal("hello world", Output(layout)));
        Assert.Equal("Decode", On(layout, "b64-mode"));
        Assert.Equal("Text", On(layout, "b64-kind"));
        Assert.Equal("Text", layout.Find("#b64-type").TextContent);
        Assert.Equal(Base64Page.PastedName, layout.Find("#b64-source").TextContent);
        Assert.Equal(".txt", layout.Find("#b64-ext").TextContent);
        Assert.DoesNotContain("is-empty", layout.Find(".b64-page").ClassName);
        Assert.Empty(layout.FindAll("#b64-restored"));
    }

    [Fact]
    public async Task Typing_text_in_the_empty_state_encodes_it_and_later_input_keeps_the_mode()
    {
        var layout = RenderShell<Base64Page>();

        await TypeAsync(layout, "hello");

        layout.WaitForAssertion(() => Assert.Equal("aGVsbG8=", Output(layout)));
        Assert.Equal("Encode", On(layout, "b64-mode"));
        Assert.Equal("Output · Base64", layout.Find("#b64-out-title").TextContent);
        Assert.Equal("+ / · padded", layout.Find("#b64-alphabet").TextContent);
        Assert.Equal("1 line", layout.Find("#b64-out-lines").TextContent);
        Assert.Equal("Round-trip check ✓", layout.Find("#b64-roundtrip").TextContent);
        Assert.Equal("Input 5 BOutput 8 BRatio 1.60×", layout.Find("#b64-sizes").TextContent.Replace("\n", "").Replace("  ", "").Trim());
        Assert.StartsWith("✓ Encoded in ", layout.Find("#b64-status").TextContent);

        // Valid Base64 typed later does not flip the direction: the page is no longer empty.
        await TypeAsync(layout, "aGVsbG8gd29ybGQ=");

        layout.WaitForAssertion(() => Assert.Equal("YUdWc2JHOGdkMjl5YkdRPQ==", Output(layout)));
        Assert.Equal("Encode", On(layout, "b64-mode"));
    }

    [Fact]
    public void Base64url_and_wrap_change_the_encoded_output()
    {
        Restore(new string('?', 100), mode: "encode"); // '?' encodes to "Pz8/…": slashes in the standard alphabet
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");
        Assert.Contains("/", Output(layout));
        Assert.EndsWith("==", Output(layout));

        layout.Find("#b64-url").Change(true);

        layout.WaitForAssertion(() => Assert.Equal("- _ · no padding", layout.Find("#b64-alphabet").TextContent));
        Assert.Equal("Output · base64url", layout.Find("#b64-out-title").TextContent);
        Assert.DoesNotContain("/", Output(layout));
        Assert.DoesNotContain("=", Output(layout));
        Assert.Contains("_", Output(layout));
        Assert.Contains(Toasts.Items, t => t.Message == "base64url on — encodes with - and _, no padding");

        layout.Find("#b64-wrap").Change(true);

        layout.WaitForAssertion(() => Assert.Equal("2 lines", layout.Find("#b64-out-lines").TextContent));
        Assert.Equal([76, 58], Output(layout).Split('\n').Select(l => l.Length));
        layout.WaitForAssertion(() => Assert.Equal(new Base64Options("encode", "text", true, "utf-8", true), ToolState.Values[$"{Tool}/options"]),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void The_error_state_shows_the_badge_callout_marker_and_tip()
    {
        Restore(Base64Samples.ErrorExample);

        var layout = RenderShell<Base64Page>();

        layout.WaitForElement("#b64-callout");
        Assert.Equal("Invalid at Ln 2, Col 21", layout.Find("#b64-badge").TextContent);
        Assert.Equal("Can’t decode: invalid character at line 2, column 21", layout.Find("#b64-callout .callout-title").TextContent);
        Assert.Equal("“#” is not in the Base64 alphabet. This looks like a JWT: split it at the dots and decode each part, or remove the stray character.",
            layout.Find("#b64-callout-body").TextContent);
        Assert.Equal(["Jump to error", "Ignore invalid characters"], layout.FindAll("#b64-callout button").Select(b => b.TextContent));
        Assert.Equal("Tip: - and _ are accepted automatically (base64url), and missing = padding is fine.", layout.Find("#b64-tip").TextContent.Trim());
        Assert.Equal("✕ 1 error", layout.Find("#b64-status").TextContent);
        Assert.Contains("1 error", layout.Find("#b64-foot-error").TextContent);
        Assert.Contains("Ln 2, Col 21", layout.Find(".b64-input .editor-foot").TextContent);
        var marker = Assert.Single(Input(layout).Markers!);
        Assert.Equal((2, 21, 22), (marker.Line, marker.Column, marker.EndColumn));
        Assert.Equal("'#' is not a Base64 character", marker.Inline);

        layout.Find("#b64-jump").Click();
        layout.WaitForAssertion(() => Assert.Equal([7, 2, 21], EditorJs.Invocations["revealLine"].Last().Arguments));
    }

    [Fact]
    public void Ignoring_invalid_characters_decodes_and_says_how_many()
    {
        Restore(Base64Samples.ErrorExample);
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-callout");

        layout.Find("#b64-ignore").Click();

        layout.WaitForAssertion(() => Assert.Equal("1 character ignored", layout.Find("#b64-ignored").TextContent));
        Assert.Empty(layout.FindAll("#b64-callout"));
        Assert.StartsWith("""{"alg":"RS256","kid":"k1-prod-2026-12"}""", Output(layout));
        Assert.Empty(Input(layout).Markers!);
    }

    [Fact]
    public void A_wrong_length_has_its_own_callout()
    {
        Restore("abcde");

        var layout = RenderShell<Base64Page>();

        layout.WaitForElement("#b64-callout");
        Assert.Equal("Can’t decode: 5 Base64 characters is not a valid length", layout.Find("#b64-callout .callout-title").TextContent);
        Assert.Equal("A single leftover character at the end can’t encode a byte — remove it or check for truncation.", layout.Find("#b64-callout-body").TextContent);
        Assert.Empty(layout.FindAll("#b64-callout button"));
    }

    [Fact]
    public void A_data_uri_image_shows_the_prefix_badge_size_and_transparency()
    {
        Restore("data:image/png;base64," + Convert.ToBase64String(_png));

        var layout = RenderShell<Base64Page>();

        layout.WaitForElement("#b64-sizes");
        Assert.Equal("data URI detected: image/png", layout.Find("#b64-badge").TextContent);
        Assert.Contains("prefix stripped before decoding", layout.Find("#b64-input-head").TextContent);
        Assert.Equal("Image", On(layout, "b64-kind"));
        Assert.Equal("PNG · 1 × 1", layout.Find("#b64-type").TextContent);
        Assert.Equal(".png", layout.Find("#b64-ext").TextContent);
        Assert.Equal("Transparency yes", layout.Find("#b64-alpha").TextContent);
        Assert.StartsWith("Copy image", layout.FindAll("#b64-copy").Single().TextContent);
        Assert.Equal(new EditorHighlight(1, 1, 23, "b64-dim"), Assert.Single(Input(layout).Highlights!));
    }

    [Fact]
    public async Task Clear_shows_an_undo_toast_and_undo_restores_the_input()
    {
        Restore(Base64Samples.InvoiceBase64, sourceName: Base64Samples.InvoiceFileName);
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        layout.Find("#b64-clear").Click();

        layout.WaitForElement(".b64-empty-top");
        Toast? toast = null;
        layout.WaitForAssertion(() => toast = Assert.Single(Toasts.Items, t => t.Undo is not null));
        Assert.Equal("Input cleared", toast!.Message);
        Assert.Equal("", Input(layout).Value);

        await layout.InvokeAsync(() => Toasts.UndoAsync(toast.Id));

        layout.WaitForAssertion(() => Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent));
        Assert.Equal(Base64Samples.InvoiceBase64, Input(layout).Value);
        Assert.Equal(Base64Samples.InvoiceFileName, layout.Find("#b64-source").TextContent);
        Assert.Equal("Decode", On(layout, "b64-mode"));
    }

    [Fact]
    public void Try_a_sample_loads_the_pdf_as_decode_input()
    {
        var layout = RenderShell<Base64Page>();

        layout.Find("#b64-sample").Click();

        layout.WaitForAssertion(() => Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent));
        Assert.Equal("invoice_INV-2026-1187", layout.Find("#b64-file-name").GetAttribute("value"));
        Assert.Contains("sample", layout.Find(".b64-input .editor-head").TextContent);
    }

    [Fact]
    public void Download_saves_the_typed_name_with_the_detected_extension()
    {
        Base64Js.Setup<string>("download", _ => true).SetResult("downloaded");
        Restore(Base64Samples.InvoiceBase64);
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        layout.Find("#b64-file-name").Input("march: invoice/7");
        layout.Find("#b64-download").Click();

        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message.StartsWith("Saved march invoice7.pdf (", StringComparison.Ordinal)));
        var download = Base64Js.Invocations["download"].Single();
        Assert.Equal("march invoice7.pdf", download.Arguments[0]); // characters a file name cannot have are dropped
        Assert.Equal(false, download.Arguments[1]);                // the web channel downloads; only the desktop window asks where
    }

    [Fact]
    public void Copy_and_data_uri_use_the_whole_output()
    {
        Base64Js.Setup<bool>("copyText", _ => true).SetResult(true);
        Restore("hello", mode: "encode");
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        layout.Find("#b64-copy").Click();
        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "Copied output (8 B)"));
        Assert.Equal("aGVsbG8=", Base64Js.Invocations["copyText"].Last().Arguments[0]);

        layout.Find("#b64-datauri").Click();
        layout.WaitForAssertion(() => Assert.Equal("data:text/plain;charset=utf-8;base64,aGVsbG8=", Base64Js.Invocations["copyText"].Last().Arguments[0]));
    }

    [Fact]
    public void Blocked_clipboard_explains_the_keyboard_paste_and_focuses_the_input()
    {
        Base64Js.Setup<bool>("readClipboard").SetResult(false);
        var layout = RenderShell<Base64Page>();

        layout.Find("#b64-paste").Click();

        layout.WaitForAssertion(() => Assert.Equal("Clipboard access was blocked — press Ctrl+V in the input instead", Assert.Single(Toasts.Items).Message));
        layout.WaitForAssertion(() => Assert.NotEmpty(EditorJs.Invocations["focus"]));
    }

    [Fact]
    public void Paste_reads_the_clipboard_and_picks_the_direction()
    {
        Base64Js.Setup<bool>("readClipboard").SetResult(true);
        Pending("aGVsbG8gd29ybGQ="u8.ToArray());
        var layout = RenderShell<Base64Page>();

        layout.Find("#b64-paste").Click();

        layout.WaitForAssertion(() => Assert.Equal("hello world", Output(layout)));
        Assert.Equal("Decode", On(layout, "b64-mode"));
        Assert.Contains("from clipboard", layout.Find(".b64-input .editor-head").TextContent);
    }

    [Fact]
    public async Task A_dropped_file_is_encoded_and_use_output_as_input_decodes_it_again()
    {
        var layout = RenderShell<Base64Page>();
        Pending(Base64Samples.InvoicePdf);

        await PageCallbacks().OnFileLoaded("contract-signed.pdf", Base64Samples.InvoicePdf.Length, "application/pdf", null, "dropped");

        layout.WaitForAssertion(() => Assert.Equal(Base64Codec.Encode(Base64Samples.InvoicePdf, new EncodeOptions()), Output(layout)));
        Assert.Equal("Encode", On(layout, "b64-mode"));
        Assert.Equal("File", On(layout, "b64-kind"));
        Assert.Equal("Input · File", layout.Find("#b64-input-title").TextContent);
        Assert.Equal("contract-signed.pdf", layout.Find("#b64-file-name-in").TextContent);
        Assert.Contains("application/pdf", layout.Find("#b64-file").TextContent);
        Assert.Contains("dropped file", layout.Find("#b64-file").TextContent);
        Assert.Contains(Toasts.Items, t => t.Message.StartsWith("Opened contract-signed.pdf (", StringComparison.Ordinal));
        // A file being encoded is not kept; its size is, for the note after a restart.
        layout.WaitForAssertion(() => Assert.Equal(new Base64Input("", "contract-signed.pdf", Base64Samples.InvoicePdf.Length), ToolState.Values[$"{Tool}/input"]),
            TimeSpan.FromSeconds(5));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(Base64Tool.UseOutput));

        layout.WaitForAssertion(() => Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent));
        Assert.Equal("Decode", On(layout, "b64-mode"));
        Assert.Equal("contract-signed.pdf.b64", layout.Find("#b64-source").TextContent);
        Assert.Equal("contract-signed", layout.Find("#b64-file-name").GetAttribute("value"));
    }

    [Fact]
    public async Task A_b64_file_and_a_text_file_of_base64_are_decoded_and_other_text_is_encoded()
    {
        var layout = RenderShell<Base64Page>();

        Pending(Encoding.UTF8.GetBytes(Base64Samples.InvoiceBase64));
        await PageCallbacks().OnFileLoaded("invoice_INV-2026-1187.b64", 100, "", null, "opened");
        layout.WaitForAssertion(() => Assert.Equal("PDF · 2 pages", layout.Find("#b64-type").TextContent));
        Assert.Equal("invoice_INV-2026-1187.b64", layout.Find("#b64-source").TextContent);
        Assert.Equal("invoice_INV-2026-1187", layout.Find("#b64-file-name").GetAttribute("value"));
        Assert.Contains("opened file", layout.Find(".b64-input .editor-head").TextContent);

        Pending("aGVsbG8gd29ybGQ=\n"u8.ToArray());
        await PageCallbacks().OnFileLoaded("token.txt", 17, "text/plain", null, "dropped");
        layout.WaitForAssertion(() => Assert.Equal("hello world", Output(layout)));
        Assert.Equal("Decode", On(layout, "b64-mode"));

        Pending("just some notes\n"u8.ToArray());
        await PageCallbacks().OnFileLoaded("notes.txt", 16, "text/plain", null, "dropped");
        layout.WaitForAssertion(() => Assert.Equal("anVzdCBzb21lIG5vdGVzCg==", Output(layout)));
        Assert.Equal("Encode", On(layout, "b64-mode"));
        Assert.Equal("File", On(layout, "b64-kind"));
    }

    [Fact]
    public async Task A_file_over_the_limit_only_shows_a_toast()
    {
        Restore("hello", mode: "encode");
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        await PageCallbacks().OnFileRejected("contract-signed.pdf", 75_917_952);

        layout.WaitForAssertion(() => Assert.Contains(Toasts.Items, t => t.Message == "contract-signed.pdf is 72.4 MB — the limit is 50 MB"));
        Assert.Equal("aGVsbG8=", Output(layout));
    }

    [Fact]
    public void An_input_that_was_too_large_to_keep_is_explained()
    {
        Restore(new Base64Options("decode", "file"), new Base64Input("", "big.b64", 12_897_485));

        var layout = RenderShell<Base64Page>();

        Assert.Equal("Restored options · last input (12.3 MB) was too large to keep", layout.Find("#b64-restored").TextContent);
        Assert.Equal("Decode", On(layout, "b64-mode"));
        Assert.Contains("is-empty", layout.Find(".b64-page").ClassName);
    }

    [Fact]
    public void A_long_input_is_folded_until_show_all()
    {
        var text = string.Join('\n', Enumerable.Repeat("QUJD", 5412));
        Restore(text);
        var layout = RenderShell<Base64Page>();
        layout.WaitForElement("#b64-sizes");

        Assert.Equal("… 3,412 more lines folded for speed — show all", layout.Find("#b64-show-all").TextContent);
        Assert.True(Input(layout).ReadOnly);
        Assert.Equal(2000, Input(layout).Value!.Split('\n').Length);
        Assert.Contains("16,236 bytes", layout.Find("#b64-sizes").TextContent); // everything was decoded, not only the head

        layout.Find("#b64-show-all").Click();

        layout.WaitForAssertion(() => Assert.Equal(text, Input(layout).Value));
        Assert.False(Input(layout).ReadOnly);
        Assert.Empty(layout.FindAll("#b64-show-all"));
    }

    [Fact]
    public async Task Switching_direction_keeps_the_text_and_converts_the_other_way()
    {
        Restore("aGVsbG8=");
        var layout = RenderShell<Base64Page>();
        layout.WaitForAssertion(() => Assert.Equal("hello", Output(layout)));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(Base64Tool.SwitchMode));

        layout.WaitForAssertion(() => Assert.Equal("YUdWc2JHOD0=", Output(layout)));
        Assert.Equal("Encode", On(layout, "b64-mode"));
        Assert.Equal("aGVsbG8=", Input(layout).Value);
    }

    [Fact]
    public void Palette_lists_the_spec_actions_in_order_with_platform_keys()
    {
        var tool = new Base64Tool();

        Assert.Equal(
        [
            "Encode / decode now", "Switch encode ↔ decode", "Use output as input", "Toggle base64url alphabet (- _ no padding)",
            "Open file… (any type)", "Paste from clipboard", "Copy output", "Download decoded file", "Copy output as data: URI", "Clear input",
        ], tool.Actions.Select(a => a.Label));
        Assert.True(tool.Actions.Single(a => a.Id == Base64Tool.Clear).Undoable);
        Assert.All(tool.Actions.Where(a => a.Keys is not null), a => Assert.True(a.InTextFields));
        Assert.Equal(["Ctrl+Enter", "Ctrl+Shift+E", "Ctrl+Shift+S", "Ctrl+O", "Ctrl+Shift+V", "Ctrl+Shift+C", "Ctrl+S"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(KeyPlatform.Windows)));
        Assert.Equal(["⌘↵", "⌘⇧E", "⌘⇧S", "⌘O", "⌘⇧V", "⌘⇧C", "⌘S"],
            tool.Shortcuts.Single().Rows.Select(r => r.Keys.ToDisplayString(KeyPlatform.Mac)));
    }

    /// <summary>Bytes held by the fake browser, read the way the page reads a file or the clipboard.</summary>
    private sealed class FakeStream(byte[] bytes) : IJSStreamReference
    {
        public long Length => bytes.Length;

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(bytes));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
