using System.Buffers.Binary;
using System.Text;
using DevTools.Core.Base64;

namespace DevTools.Core.Tests.Base64;

/// <summary>The v1.4.0 spec's Core cases: codec, decoder errors, content sniffing, sizes, hex, wording and state.</summary>
public class Base64Tests
{
    private static readonly EncodeOptions _standard = new();
    private static readonly EncodeOptions _url = new(Base64Alphabet.Url, Pad: false);

    private static DecodeResult.Ok Ok(string input, bool ignoreInvalid = false) =>
        Assert.IsType<DecodeResult.Ok>(Base64Codec.Decode(input, ignoreInvalid));

    // ---------- encode ----------

    [Fact]
    public void Encode_hello_in_both_alphabets_and_empty_input()
    {
        Assert.Equal("aGVsbG8=", Base64Codec.EncodeText("hello", TextEncodingKind.Utf8, _standard));
        Assert.Equal("aGVsbG8", Base64Codec.EncodeText("hello", TextEncodingKind.Utf8, _url));
        Assert.Equal("", Base64Codec.Encode([], _standard));
        Assert.Equal("", Base64Codec.Encode([], _url));
    }

    [Fact]
    public void Encode_uses_the_alphabet_and_padding_asked_for()
    {
        byte[] bytes = [0xFB, 0xFF];

        Assert.Equal("+/8=", Base64Codec.Encode(bytes, _standard));
        Assert.Equal("-_8", Base64Codec.Encode(bytes, _url));
        Assert.Equal("+/8", Base64Codec.Encode(bytes, new EncodeOptions(Pad: false)));
        Assert.Equal("-_8=", Base64Codec.Encode(bytes, new EncodeOptions(Base64Alphabet.Url, Pad: true)));
    }

    [Fact]
    public void Encode_text_with_other_encodings()
    {
        Assert.Equal("6QA=", Base64Codec.EncodeText("é", TextEncodingKind.Utf16Le, _standard));
        Assert.Equal("6Q==", Base64Codec.EncodeText("é", TextEncodingKind.Latin1, _standard));
        Assert.Equal("w6k=", Base64Codec.EncodeText("é", TextEncodingKind.Utf8, _standard));
    }

    [Fact]
    public void Encode_jwt_payload_as_base64url_has_no_padding()
    {
        // The mockup's numbers (94 B → 126 chars) were illustrative; this is the real payload it shows.
        var bytes = Encoding.UTF8.GetBytes(Base64Samples.JwtPayload);

        var encoded = Base64Codec.Encode(bytes, _url);

        Assert.Equal(89, bytes.Length);
        Assert.Equal(119, encoded.Length);
        Assert.DoesNotContain('=', encoded);
        Assert.Equal("ewogICJzdWIiOiAidXNyXzAxSkU4UTRNMlQiLAogICJzY29wZSI6ICJvcmRlcnM6cmVhZCBvcmRlcnM6d3JpdGUiLAogICJleHAiOiAxNzk2MjA4MDc3Cn0", encoded);
    }

    [Fact]
    public void Wrap_at_76_breaks_a_100_byte_input_into_76_and_60()
    {
        var encoded = Base64Codec.Encode(new byte[100], new EncodeOptions(WrapAt: 76));

        Assert.Equal([76, 60], encoded.Split('\n').Select(l => l.Length));
        Assert.Equal(new byte[100], Ok(encoded).Bytes);
    }

    [Fact]
    public void Data_uri_is_always_standard_and_padded()
    {
        Assert.Equal("data:image/png;base64,+/8=", Base64Codec.ToDataUri([0xFB, 0xFF], "image/png"));
    }

    // ---------- decode ----------

    [Theory]
    [InlineData("aGVsbG8=", "hello", Base64Alphabet.Standard, true)]
    [InlineData("aGVsbG8", "hello", Base64Alphabet.Standard, false)]
    [InlineData("aGVs bG8=\n", "hello", Base64Alphabet.Standard, true)]
    [InlineData("  aGVs\r\n\tbG8  ", "hello", Base64Alphabet.Standard, false)]
    public void Decode_accepts_missing_padding_and_whitespace(string input, string expected, Base64Alphabet alphabet, bool padded)
    {
        var ok = Ok(input);

        Assert.Equal(expected, Encoding.UTF8.GetString(ok.Bytes));
        Assert.Equal(alphabet, ok.Alphabet);
        Assert.Equal(padded, ok.Padded);
        Assert.Equal(0, ok.IgnoredCount);
        Assert.Null(ok.DataUriMimeType);
    }

    [Theory]
    [InlineData("-_8")]
    [InlineData("-_8=")]
    [InlineData("+/8=")]
    [InlineData("+/8")]
    public void Decode_accepts_both_alphabets(string input)
    {
        var ok = Ok(input);

        Assert.Equal([0xFB, 0xFF], ok.Bytes);
        Assert.Equal(input[0] == '-' ? Base64Alphabet.Url : Base64Alphabet.Standard, ok.Alphabet);
    }

    [Fact]
    public void Decode_strips_a_data_uri_prefix_and_reports_its_type()
    {
        var png = Png(512, 512, colourType: 6);
        var input = "data:image/png;base64," + Convert.ToBase64String(png);

        var ok = Ok(input);

        Assert.Equal("image/png", ok.DataUriMimeType);
        Assert.Equal(22, ok.DataUriPrefixLength);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], ok.Bytes[..4]);
        Assert.Equal(png, ok.Bytes);
    }

    [Theory]
    [InlineData("data:;base64,aGVsbG8=", "text/plain")]
    [InlineData("DATA:Text/Plain;charset=utf-8;BASE64,aGVsbG8=", "text/plain")]
    [InlineData("\n  data:application/pdf;base64,aGVsbG8=", "application/pdf")]
    public void Data_uri_headers_are_read_loosely(string input, string mime)
    {
        var ok = Ok(input);

        Assert.Equal(mime, ok.DataUriMimeType);
        Assert.Equal("hello", Encoding.UTF8.GetString(ok.Bytes));
    }

    [Fact]
    public void An_invalid_character_is_reported_with_line_column_and_the_jwt_hint()
    {
        var result = Base64Codec.Decode(Base64Samples.ErrorExample);

        var error = Assert.IsType<DecodeResult.InvalidChar>(result);
        Assert.Equal(new DecodeResult.InvalidChar(2, 21, 53, '#', LooksLikeJwt: true), error);
        Assert.Equal("Can’t decode: invalid character at line 2, column 21", Base64Text.ErrorTitle(error));
        Assert.Equal("“#” is not in the Base64 alphabet. This looks like a JWT: split it at the dots and decode each part, or remove the stray character.",
            Base64Text.ErrorBody(Base64Samples.ErrorExample, error));
        Assert.Equal("'#' is not a Base64 character", Base64Text.ErrorInline(Base64Samples.ErrorExample, error));
        Assert.Equal("Invalid at Ln 2, Col 21", Base64Text.ErrorBadge(error));
    }

    [Fact]
    public void Ignoring_invalid_characters_decodes_and_counts_them()
    {
        var ok = Ok(Base64Samples.ErrorExample, ignoreInvalid: true);

        Assert.Equal(1, ok.IgnoredCount);
        Assert.Equal("""{"alg":"RS256","kid":"k1-prod-2026-12"}{"sub":"usr_01JE8Q4M2T"}""", Encoding.UTF8.GetString(ok.Bytes));
    }

    [Fact]
    public void Column_counts_from_the_line_start_with_crlf_and_a_data_uri_prefix()
    {
        var crlf = Assert.IsType<DecodeResult.InvalidChar>(Base64Codec.Decode("aGVs\r\nbG8*"));
        Assert.Equal((2, 4, 9, '*', false), (crlf.Line, crlf.Column, crlf.Offset, crlf.Character, crlf.LooksLikeJwt));

        var uri = Assert.IsType<DecodeResult.InvalidChar>(Base64Codec.Decode("data:text/plain;base64,aG!s"));
        Assert.Equal((1, 26), (uri.Line, uri.Column));
    }

    [Theory]
    [InlineData("aGVs=bG8", 5)]   // padding in the middle: the '=' is the stray character
    [InlineData("aGVsbG8===", 10)] // a third '='
    [InlineData("=aGVsbG8", 1)]   // padding before any data
    public void Misplaced_padding_is_an_invalid_character(string input, int column)
    {
        var error = Assert.IsType<DecodeResult.InvalidChar>(Base64Codec.Decode(input));

        Assert.Equal('=', error.Character);
        Assert.Equal(column, error.Column);
        Assert.Equal("hello", Encoding.UTF8.GetString(Ok(input, ignoreInvalid: true).Bytes));
    }

    [Fact]
    public void A_single_leftover_character_is_an_invalid_length()
    {
        var error = Assert.IsType<DecodeResult.InvalidLength>(Base64Codec.Decode("abcde"));

        Assert.Equal(5, error.Base64CharCount);
        Assert.Equal("Can’t decode: 5 Base64 characters is not a valid length", Base64Text.ErrorTitle(error));
        Assert.Equal("A single leftover character at the end can’t encode a byte — remove it or check for truncation.", Base64Text.ErrorBody("abcde", error));
    }

    [Fact]
    public void Empty_and_whitespace_input_decode_to_no_bytes()
    {
        Assert.Empty(Ok("").Bytes);
        Assert.Empty(Ok(" \n ").Bytes);
    }

    [Fact]
    public void Characters_are_named_as_people_see_them()
    {
        const string emoji = "aGVs😀bG8=";
        var error = Assert.IsType<DecodeResult.InvalidChar>(Base64Codec.Decode(emoji));
        Assert.Equal("“😀” is not in the Base64 alphabet.", Base64Text.ErrorBody(emoji, error));

        const string nbsp = "aGVs bG8=";
        var space = Assert.IsType<DecodeResult.InvalidChar>(Base64Codec.Decode(nbsp));
        Assert.Equal("'U+00A0' is not a Base64 character", Base64Text.ErrorInline(nbsp, space));
    }

    [Fact]
    public void Round_trip_of_1000_random_arrays_in_both_alphabets()
    {
        var random = new Random(20261205);
        for (var i = 0; i < 1000; i++)
        {
            var bytes = new byte[random.Next(0, 300)];
            random.NextBytes(bytes);

            Assert.Equal(bytes, Ok(Base64Codec.Encode(bytes, _standard)).Bytes);
            Assert.Equal(bytes, Ok(Base64Codec.Encode(bytes, _url)).Bytes);
            Assert.Equal(bytes, Ok(Base64Codec.Encode(bytes, new EncodeOptions(WrapAt: 76))).Bytes);
        }
    }

    [Theory]
    [InlineData("aGVsbG8gd29ybGQ=", true)]
    [InlineData("aGVsbG8gd29ybGQ", true)]
    [InlineData("aGVsbG8g\nd29ybGQ=", true)]      // wrapped
    [InlineData("data:image/png;base64,iVBORw==", true)]
    [InlineData("aGVsbG8", false)]                // under 8 characters
    [InlineData("hello world, this is text", false)] // spaces inside a line
    [InlineData("{\"a\":1}", false)]
    [InlineData("abcdefghi", false)]              // 9 characters: not a valid length
    [InlineData("", false)]
    public void Looks_like_base64_is_used_to_pick_the_mode(string input, bool expected)
    {
        Assert.Equal(expected, Base64Codec.LooksLikeBase64(input));
    }

    // ---------- sniffing ----------

    [Fact]
    public void Sniff_pdf_counts_pages_not_the_page_tree()
    {
        var header = ContentSniffer.Sniff("%PDF-1.7\n"u8);
        Assert.Equal(("application/pdf", ".pdf", "%PDF header"), (header.MimeType, header.Extension, header.Reason));
        Assert.Null(header.PdfPageCount);

        var sample = ContentSniffer.Sniff(Base64Samples.InvoicePdf);
        Assert.Equal(2, sample.PdfPageCount);
        Assert.Equal("PDF · 2 pages", Base64Text.TypeBadge(sample));
        Assert.Equal("%PDF-1.7 → application/pdf", Base64Text.SignatureChip(Base64Samples.InvoicePdf, sample));

        var onePage = ContentSniffer.Sniff("%PDF-1.4\n<< /Type/Pages /Kids [2 0 R] >>\n<< /Type\n/Page /Parent 1 0 R >>\n<< /Type /PageLabels >>"u8);
        Assert.Equal(1, onePage.PdfPageCount);
        Assert.Equal("PDF · 1 page", Base64Text.TypeBadge(onePage));
    }

    [Fact]
    public void The_sample_pdf_is_well_formed()
    {
        var text = Encoding.Latin1.GetString(Base64Samples.InvoicePdf);
        var startXref = int.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..text.LastIndexOf("\n%%EOF", StringComparison.Ordinal)]);

        Assert.StartsWith("xref\n0 8\n", text[startXref..]);
        // Every entry in the table points at "<n> 0 obj".
        var entries = text[(startXref + 9)..].Split('\n').Skip(1).Take(7).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            Assert.StartsWith($"{i + 1} 0 obj\n", text[int.Parse(entries[i][..10])..]);
        }

        Assert.Equal(Base64Samples.InvoicePdf, Ok(Base64Samples.InvoiceBase64).Bytes);
        Assert.All(Base64Samples.InvoiceBase64.Split('\n'), line => Assert.True(line.Length <= 76));
        Assert.True(Base64Codec.LooksLikeBase64(Base64Samples.InvoiceBase64));
    }

    [Fact]
    public void Sniff_png_reads_size_and_alpha()
    {
        var rgba = ContentSniffer.Sniff(Png(512, 512, colourType: 6));
        Assert.Equal(("image/png", ".png"), (rgba.MimeType, rgba.Extension));
        Assert.Equal(new ImageInfo("PNG", 512, 512, true), rgba.Image);
        Assert.Equal("PNG · 512 × 512", Base64Text.TypeBadge(rgba));

        Assert.Equal(new ImageInfo("PNG", 3, 2, false), ContentSniffer.Sniff(Png(3, 2, colourType: 2)).Image);
        Assert.Equal(new ImageInfo("PNG", 3, 2, true), ContentSniffer.Sniff(Png(3, 2, colourType: 3, transparencyChunk: true)).Image);
        Assert.Equal(new ImageInfo("PNG", 3, 2, false), ContentSniffer.Sniff(Png(3, 2, colourType: 3)).Image);
    }

    [Fact]
    public void Sniff_jpeg_reads_the_start_of_frame_dimensions()
    {
        byte[] jpeg =
        [
            0xFF, 0xD8,                                           // start of image
            0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46,                   // APP0, length 4
            0xFF, 0xC4, 0x00, 0x03, 0x00,                         // DHT (in the SOF range, but not a frame)
            0xFF, 0xC2, 0x00, 0x0B, 0x08, 0x01, 0xE0, 0x02, 0x80, 0x03, 0x00, 0x00, // SOF2: 480 high, 640 wide
        ];

        var sniff = ContentSniffer.Sniff(jpeg);

        Assert.Equal(("image/jpeg", ".jpg"), (sniff.MimeType, sniff.Extension));
        Assert.Equal(new ImageInfo("JPEG", 640, 480, false), sniff.Image);
    }

    [Fact]
    public void Sniff_gif_reads_size_and_the_transparency_flag()
    {
        byte[] header = [.. "GIF89a"u8, 0x40, 0x01, 0xF0, 0x00, 0x00, 0x00, 0x00]; // 320 × 240, no colour table
        byte[] transparent = [.. header, 0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x2C];
        byte[] opaque = [.. header, 0x21, 0xFE, 0x02, 0x68, 0x69, 0x00, 0x21, 0xF9, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2C];

        Assert.Equal(new ImageInfo("GIF", 320, 240, true), ContentSniffer.Sniff(transparent).Image);
        Assert.Equal(new ImageInfo("GIF", 320, 240, false), ContentSniffer.Sniff(opaque).Image);
        Assert.Equal(".gif", ContentSniffer.Sniff(header).Extension);
    }

    [Fact]
    public void Sniff_webp_reads_all_three_layouts()
    {
        // VP8X: flags (alpha = 0x10), then width-1 and height-1 as 24-bit little-endian.
        byte[] extended = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0x10, 0, 0, 0, 0xFF, 0x01, 0x00, 0xFF, 0x00, 0x00];
        // "VP8 ": frame tag (3), start code 9D 01 2A, width and height as 14-bit little-endian.
        byte[] lossy = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8, 10, 0, 0, 0, 0, 0, 0, 0x9D, 0x01, 0x2A, 0x80, 0x02, 0xE0, 0x01];
        // VP8L: 0x2F, then 14 bits width-1, 14 bits height-1, 1 bit alpha.
        var bits = 99u | (49u << 14) | (1u << 28);
        byte[] lossless = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8L"u8, 10, 0, 0, 0, 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0, 0, 0];

        Assert.Equal(new ImageInfo("WebP", 512, 256, true), ContentSniffer.Sniff(extended).Image);
        Assert.Equal(new ImageInfo("WebP", 640, 480, false), ContentSniffer.Sniff(lossy).Image);
        Assert.Equal(new ImageInfo("WebP", 100, 50, true), ContentSniffer.Sniff(lossless).Image);
        Assert.Equal(("image/webp", ".webp"), (ContentSniffer.Sniff(extended).MimeType, ContentSniffer.Sniff(extended).Extension));
    }

    [Fact]
    public void Sniff_zip_svg_text_and_binary()
    {
        Assert.Equal(("application/zip", ".zip"), Pair(ContentSniffer.Sniff([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00])));
        Assert.Equal(("image/svg+xml", ".svg"), Pair(ContentSniffer.Sniff("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8)));
        Assert.Equal(("image/svg+xml", ".svg"), Pair(ContentSniffer.Sniff("<?xml version=\"1.0\"?>\n<svg width=\"4\"/>"u8)));
        Assert.Equal(("text/plain", ".txt"), Pair(ContentSniffer.Sniff("<?xml version=\"1.0\"?>\n<note/>"u8)));
        Assert.Equal(("text/plain", ".txt"), Pair(ContentSniffer.Sniff("héllo wörld\n"u8)));
        Assert.Equal(("text/plain", ".txt"), Pair(ContentSniffer.Sniff([])));

        var random = new byte[256];
        new Random(7).NextBytes(random);
        var binary = ContentSniffer.Sniff(random);
        Assert.Equal(("application/octet-stream", ".bin"), Pair(binary));
        Assert.Equal("Binary", Base64Text.TypeBadge(binary));
        Assert.Equal(("application/octet-stream", ".bin"), Pair(ContentSniffer.Sniff([0x68, 0x69, 0x00, 0x01]))); // ASCII with NUL bytes
        Assert.Equal(("application/octet-stream", ".bin"), Pair(ContentSniffer.Sniff([0xC3, 0x28]))); // invalid UTF-8

        static (string, string) Pair(SniffResult sniff) => (sniff.MimeType, sniff.Extension);
    }

    // ---------- sizes, hex, wording ----------

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(94, "94 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(7381, "7.2 KB")]
    [InlineData(190_872, "186.4 KB")]
    [InlineData(52_428_800, "50.0 MB")]
    public void Byte_sizes_are_1024_based_with_one_decimal(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSize.Format(bytes));
    }

    [Fact]
    public void Ratio_and_thousands_do_not_depend_on_the_machine_culture()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            Assert.Equal("190,872", ByteSize.Thousands(190_872));
            Assert.Equal("0.75×", ByteSize.Ratio(254_496, 190_872));
            Assert.Equal("1.34×", ByteSize.Ratio(89, 119));
            Assert.Equal("–", ByteSize.Ratio(0, 0));
            Assert.Equal("7.2 KB", ByteSize.Format(7381));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Hex_dump_has_offset_hex_and_ascii_columns_and_a_cap()
    {
        var dump = HexDump.Format("%PDF-1.7\nhello, hex dump"u8);

        Assert.Equal(
            "00000000  25 50 44 46 2d 31 2e 37  0a 68 65 6c 6c 6f 2c 20  |%PDF-1.7.hello, |\n" +
            "00000010  68 65 78 20 64 75 6d 70                           |hex dump|", dump);
        Assert.Equal("", HexDump.Format([]));
        Assert.Equal(HexDump.MaxBytes / 16, HexDump.Format(new byte[HexDump.MaxBytes + 100]).Split('\n').Length);
    }

    [Fact]
    public void Wording_for_badges_feet_and_status()
    {
        Assert.Equal("Standard alphabet · padded", Base64Text.AlphabetFoot(Ok("aGVsbG8=")));
        Assert.Equal("URL-safe alphabet · no padding", Base64Text.AlphabetFoot(Ok("-_8")));
        Assert.Equal("- _ · no padding", Base64Text.AlphabetBadge(true));
        Assert.Equal("+ / · padded", Base64Text.AlphabetBadge(false));
        Assert.Equal("Output · base64url", Base64Text.EncodeTitle(true));
        Assert.Equal("Decoded in 4 ms", Base64Text.Done(Base64Mode.Decode, TimeSpan.FromMilliseconds(4.2)));
        Assert.Equal("Encoded in <1 ms", Base64Text.Done(Base64Mode.Encode, TimeSpan.FromMilliseconds(0.3)));
        Assert.Equal("contract-signed.pdf is 72.4 MB — the limit is 50 MB", Base64Text.TooLarge("contract-signed.pdf", 75_917_952));
        Assert.Equal("Restored options · last input (12.3 MB) was too large to keep", Base64Text.RestoredWithoutInput(12_897_485));
        Assert.Equal("1 line", Base64Text.Lines(1));
        Assert.Equal("248,612 chars", Base64Text.Chars(248_612));
        Assert.Equal("invoice.final", Base64Text.Stem("invoice.final.pdf"));
        Assert.Equal("decoded", Base64Text.Stem(null));
        Assert.Equal(".env", Base64Text.Stem(".env"));
        Assert.True(Base64Text.IsBase64FileName("invoice.B64"));
        Assert.True(Base64Text.IsBase64FileName("a.base64"));
        Assert.False(Base64Text.IsBase64FileName("a.txt"));
    }

    [Fact]
    public void Long_input_is_folded_to_its_first_lines()
    {
        Assert.Null(Base64Text.Fold("short"));

        var lines = string.Join('\n', Enumerable.Repeat("QUJD", 5412));
        var (head, hidden) = Base64Text.Fold(lines)!.Value;
        Assert.Equal(2000, head.Split('\n').Length);
        Assert.Equal(3412, hidden);

        var oneLine = new string('A', Base64Limits.FoldChars + 10);
        var (cut, rest) = Base64Text.Fold(oneLine)!.Value;
        Assert.Equal(Base64Limits.FoldChars, cut.Length);
        Assert.Equal(1, rest);
    }

    // ---------- conversion as the page runs it ----------

    [Fact]
    public void Converter_encodes_text_with_the_round_trip_check()
    {
        var result = Base64Converter.Run(new ConvertRequest(Base64Mode.Encode, Base64Kind.Text, Base64Samples.JwtPayload, Base64Url: true), TestContext.Current.CancellationToken);

        var encoded = Assert.IsType<ConvertResult.Encoded>(result);
        Assert.Equal(119, encoded.Output.Length);
        Assert.Equal(89, encoded.Source.Length);
        Assert.True(encoded.RoundTrip);
        Assert.Equal(1, encoded.Lines);
        Assert.Equal("text/plain;charset=utf-8", encoded.MimeType);
    }

    [Fact]
    public void Converter_encodes_a_file_and_wraps()
    {
        var request = new ConvertRequest(Base64Mode.Encode, Base64Kind.File, "ignored", Base64Samples.InvoicePdf, "application/pdf", Wrap76: true);

        var encoded = Assert.IsType<ConvertResult.Encoded>(Base64Converter.Run(request, TestContext.Current.CancellationToken));

        Assert.Equal(Base64Samples.InvoiceBase64, encoded.Output);
        Assert.Equal("application/pdf", encoded.MimeType);
        Assert.True(encoded.RoundTrip);
        Assert.Equal(Base64Samples.InvoiceBase64.Split('\n').Length, encoded.Lines);
    }

    [Fact]
    public void Converter_decodes_sniffs_and_reports_errors_and_nothing()
    {
        var ct = TestContext.Current.CancellationToken;

        var decoded = Assert.IsType<ConvertResult.Decoded>(Base64Converter.Run(new ConvertRequest(Base64Mode.Decode, Base64Kind.Text, Base64Samples.InvoiceBase64), ct));
        Assert.True(decoded.Sniff.IsPdf);
        Assert.Equal(Base64Samples.InvoiceBase64.Length, decoded.InputBytes);

        var failed = Assert.IsType<ConvertResult.Failed>(Base64Converter.Run(new ConvertRequest(Base64Mode.Decode, Base64Kind.Text, Base64Samples.ErrorExample), ct));
        Assert.IsType<DecodeResult.InvalidChar>(failed.Error);

        var ignored = Assert.IsType<ConvertResult.Decoded>(Base64Converter.Run(new ConvertRequest(Base64Mode.Decode, Base64Kind.Text, Base64Samples.ErrorExample, IgnoreInvalid: true), ct));
        Assert.Equal(1, ignored.Decode.IgnoredCount);

        Assert.IsType<ConvertResult.None>(Base64Converter.Run(new ConvertRequest(Base64Mode.Decode, Base64Kind.Text, "  "), ct));
        Assert.IsType<ConvertResult.None>(Base64Converter.Run(new ConvertRequest(Base64Mode.Encode, Base64Kind.Text, ""), ct));
        Assert.IsType<ConvertResult.None>(Base64Converter.Run(new ConvertRequest(Base64Mode.Encode, Base64Kind.File, "text is not the input here"), ct));
    }

    [Fact]
    public void A_cancelled_conversion_stops()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => Base64Converter.Run(new ConvertRequest(Base64Mode.Encode, Base64Kind.Text, "hello"), cts.Token));
    }

    [Fact]
    public void Options_round_trip_through_their_wire_format()
    {
        var saved = Base64Options.From(Base64Mode.Decode, Base64Kind.Image, true, TextEncodingKind.Utf16Le, true, OutputView.Hex, "app-icon");

        Assert.Equal(new Base64Options("decode", "image", true, "utf-16le", true, "hex", "app-icon"), saved);
        var json = System.Text.Json.JsonSerializer.Serialize(saved);
        Assert.Equal("""{"mode":"decode","kind":"image","base64Url":true,"textEncoding":"utf-16le","wrap76":true,"outputView":"hex","fileName":"app-icon"}""", json);

        var back = System.Text.Json.JsonSerializer.Deserialize<Base64Options>(json)!;
        Assert.Equal((Base64Mode.Decode, Base64Kind.Image, TextEncodingKind.Utf16Le, OutputView.Hex),
            (back.ModeValue, back.KindValue, back.TextEncodingValue, back.OutputViewValue));

        var unknown = new Base64Options("sideways", "video", false, "ebcdic", false, "3d", " ");
        Assert.Equal((Base64Mode.Encode, Base64Kind.Text, TextEncodingKind.Utf8, OutputView.Preview),
            (unknown.ModeValue, unknown.KindValue, unknown.TextEncodingValue, unknown.OutputViewValue));
        Assert.Equal("decoded", Base64Options.From(Base64Mode.Encode, Base64Kind.Text, false, TextEncodingKind.Utf8, false, OutputView.Preview, " ").FileName);
    }

    // ---------- performance ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_megabytes_of_base64_decode_within_the_budget()
    {
        var bytes = new byte[7_500_000]; // 10 MB of Base64
        new Random(1).NextBytes(bytes);
        var input = Base64Codec.Encode(bytes, new EncodeOptions(WrapAt: 76));

        // Warm-up, best of up to five, Debug ×2: see PerfBudget.
        PerfBudget.Within(TimeSpan.FromMilliseconds(300), "10 MB decode", () => Assert.Equal(bytes.Length, Ok(input).Bytes.Length));
    }

    // A PNG with only what the sniffer reads: signature, IHDR, an optional tRNS chunk and an empty IDAT.
    private static byte[] Png(int width, int height, byte colourType, bool transparencyChunk = false)
    {
        var png = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = colourType;
        Chunk("IHDR", header);
        if (transparencyChunk)
        {
            Chunk("tRNS", [0x00]);
        }

        Chunk("IDAT", []);
        return [.. png];

        void Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            png.AddRange(length);
            png.AddRange(Encoding.ASCII.GetBytes(type));
            png.AddRange(data);
            png.AddRange(new byte[4]); // CRC, not checked by the sniffer
        }
    }
}
