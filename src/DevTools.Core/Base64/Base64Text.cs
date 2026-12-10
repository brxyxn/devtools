using System.Globalization;
using System.Text;

namespace DevTools.Core.Base64;

/// <summary>The Base64 tool's wording and small view rules, kept here so they are tested without a browser.</summary>
public static class Base64Text
{
    public const string Tip = "- and _ are accepted automatically (base64url), and missing = padding is fine.";

    public const string JwtHint = "This looks like a JWT: split it at the dots and decode each part, or remove the stray character.";

    public const string LengthBody = "A single leftover character at the end can’t encode a byte — remove it or check for truncation.";

    /// <summary>The character as people would name it: <c>#</c>, an emoji as one unit, or <c>U+00A0</c> when invisible.</summary>
    public static string Character(string input, DecodeResult.InvalidChar error)
    {
        // DEV NOTE: a .NET string is UTF-16, like a JS string, so an emoji is two chars (a surrogate pair). Rune is
        // .NET's name for a Unicode code point — the same word and idea as Go's rune.
        if (error.Offset < input.Length && Rune.TryGetRuneAt(input, error.Offset, out var rune))
        {
            return Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format
                ? $"U+{rune.Value:X4}"
                : rune.ToString();
        }

        return $"U+{(int)error.Character:X4}";
    }

    /// <summary>"Can’t decode: invalid character at line 2, column 21" / "Can’t decode: 5 Base64 characters is not a valid length".</summary>
    public static string ErrorTitle(DecodeResult error) => error switch
    {
        DecodeResult.InvalidChar c => $"Can’t decode: invalid character at line {c.Line}, column {c.Column}",
        DecodeResult.InvalidLength l => $"Can’t decode: {ByteSize.Thousands(l.Base64CharCount)} Base64 {(l.Base64CharCount == 1 ? "character" : "characters")} is not a valid length",
        _ => "",
    };

    /// <summary>"“#” is not in the Base64 alphabet." plus the JWT hint when it applies.</summary>
    public static string ErrorBody(string input, DecodeResult error) => error switch
    {
        DecodeResult.InvalidChar c => $"“{Character(input, c)}” is not in the Base64 alphabet." + (c.LooksLikeJwt ? " " + JwtHint : ""),
        DecodeResult.InvalidLength => LengthBody,
        _ => "",
    };

    /// <summary>Shown after the line in the editor: "'#' is not a Base64 character".</summary>
    public static string ErrorInline(string input, DecodeResult.InvalidChar error) => $"'{Character(input, error)}' is not a Base64 character";

    /// <summary>"Invalid at Ln 2, Col 21" / "Invalid length".</summary>
    public static string ErrorBadge(DecodeResult error) => error is DecodeResult.InvalidChar c ? $"Invalid at Ln {c.Line}, Col {c.Column}" : "Invalid length";

    /// <summary>"Standard alphabet · padded", "URL-safe alphabet · no padding".</summary>
    public static string AlphabetFoot(DecodeResult.Ok ok) =>
        $"{(ok.Alphabet == Base64Alphabet.Url ? "URL-safe alphabet" : "Standard alphabet")} · {(ok.Padded ? "padded" : "no padding")}";

    /// <summary>"- _ · no padding" or "+ / · padded".</summary>
    public static string AlphabetBadge(bool base64Url) => base64Url ? "- _ · no padding" : "+ / · padded";

    /// <summary>"Output · base64url" or "Output · Base64".</summary>
    public static string EncodeTitle(bool base64Url) => base64Url ? "Output · base64url" : "Output · Base64";

    /// <summary>"PDF · 2 pages", "PDF", "PNG · 512 × 512", "SVG", "ZIP archive", "Text", "Binary".</summary>
    public static string TypeBadge(SniffResult sniff) => sniff switch
    {
        { IsPdf: true, PdfPageCount: { } pages } => $"PDF · {ByteSize.Thousands(pages)} {(pages == 1 ? "page" : "pages")}",
        { IsPdf: true } => "PDF",
        { Image: { Width: > 0 } image } => $"{image.Format} · {image.Width} × {image.Height}",
        { Image: { } image } => image.Format,
        { IsImage: true } => sniff.Extension[1..].ToUpperInvariant(),
        { MimeType: "application/zip" } => "ZIP archive",
        { IsText: true } => "Text",
        _ => "Binary",
    };

    /// <summary>The chip next to "Valid Base64": "%PDF-1.7 → application/pdf", "PNG signature → image/png".</summary>
    public static string SignatureChip(ReadOnlySpan<byte> bytes, SniffResult sniff)
    {
        var signature = sniff.Reason;
        if (sniff.IsPdf)
        {
            // The PDF header line itself, e.g. "%PDF-1.7".
            var end = bytes[..Math.Min(bytes.Length, 12)].IndexOfAny((byte)'\r', (byte)'\n');
            if (end > 0)
            {
                signature = Encoding.ASCII.GetString(bytes[..end]);
            }
        }

        return $"{signature} → {sniff.MimeType}";
    }

    /// <summary>"1 line", "3 lines".</summary>
    public static string Lines(int lines) => $"{ByteSize.Thousands(lines)} {(lines == 1 ? "line" : "lines")}";

    /// <summary>"248,612 chars".</summary>
    public static string Chars(int chars) => $"{ByteSize.Thousands(chars)} {(chars == 1 ? "char" : "chars")}";

    /// <summary>"Decoded in 4 ms", "Encoded in &lt;1 ms".</summary>
    public static string Done(Base64Mode mode, TimeSpan elapsed) =>
        $"{(mode == Base64Mode.Encode ? "Encoded" : "Decoded")} in {(elapsed.TotalMilliseconds < 1 ? "<1" : Math.Round(elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))} ms";

    /// <summary>"contract-signed.pdf is 72.4 MB — the limit is 50 MB".</summary>
    public static string TooLarge(string name, long bytes) =>
        $"{name} is {ByteSize.Format(bytes)} — the limit is {Base64Limits.MaxFileBytes / 1048576} MB";

    /// <summary>"Restored options · last input (12.3 MB) was too large to keep".</summary>
    public static string RestoredWithoutInput(long skippedBytes) =>
        $"Restored options · last input ({ByteSize.Format(skippedBytes)}) was too large to keep";

    /// <summary>The part of a file name before its last extension: "invoice.final.pdf" → "invoice.final".</summary>
    public static string Stem(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Base64Options.DefaultFileName;
        }

        var dot = fileName.LastIndexOf('.');
        return dot > 0 ? fileName[..dot] : fileName;
    }

    /// <summary>Whether a dropped file's name says it holds Base64 text.</summary>
    public static bool IsBase64FileName(string name) =>
        name.EndsWith(".b64", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".base64", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The start of a long text for an editor (at most <see cref="Base64Limits.FoldLines"/> lines and
    /// <see cref="Base64Limits.FoldChars"/> characters) and how many lines were left out; null when it fits.
    /// </summary>
    public static (string Head, int HiddenLines)? Fold(string text)
    {
        var span = text.AsSpan();
        var totalLines = span.Count('\n') + 1;
        if (totalLines <= Base64Limits.FoldLines && text.Length <= Base64Limits.FoldChars)
        {
            return null;
        }

        var end = 0;
        var lines = 0;
        while (lines < Base64Limits.FoldLines && end < span.Length && end < Base64Limits.FoldChars)
        {
            var next = span[end..].IndexOf('\n');
            if (next < 0)
            {
                end = span.Length;
                break;
            }

            end += next + 1;
            lines++;
        }

        end = Math.Min(end, Base64Limits.FoldChars);
        var head = text[..end];
        var shownLines = head.AsSpan().Count('\n') + (head.EndsWith('\n') ? 0 : 1);
        return (head.TrimEnd('\n', '\r'), Math.Max(1, totalLines - shownLines));
    }
}
