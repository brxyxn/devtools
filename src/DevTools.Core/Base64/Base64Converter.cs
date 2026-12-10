using System.Diagnostics;

namespace DevTools.Core.Base64;

public enum Base64Mode
{
    Encode,
    Decode,
}

/// <summary>Encode: where the bytes come from. Decode: how the result is shown.</summary>
public enum Base64Kind
{
    Text,
    File,
    Image,
}

/// <summary>How decoded bytes are shown for the File and Image kinds.</summary>
public enum OutputView
{
    Preview,
    Hex,
    Text,
}

/// <summary>Everything one conversion needs, captured when it starts so a later edit cannot change it half-way.</summary>
/// <param name="Mode">Encode or decode.</param>
/// <param name="Kind">Encode: text from the editor, or the bytes of a file. Not used by decode.</param>
/// <param name="Text">The editor text: what to encode (Encode · Text) or the Base64 to decode.</param>
/// <param name="FileBytes">The opened file (Encode · File/Image); null when none is loaded.</param>
/// <param name="FileMimeType">The file's type as the browser reported it, for data URIs.</param>
/// <param name="Base64Url">Encode with <c>- _</c> and no padding.</param>
/// <param name="TextEncoding">Encode · Text: how the text becomes bytes.</param>
/// <param name="Wrap76">Encode: break the output every 76 characters.</param>
/// <param name="IgnoreInvalid">Decode: drop characters that are not Base64 instead of failing.</param>
public sealed record ConvertRequest(
    Base64Mode Mode,
    Base64Kind Kind,
    string Text,
    byte[]? FileBytes = null,
    string? FileMimeType = null,
    bool Base64Url = false,
    TextEncodingKind TextEncoding = TextEncodingKind.Utf8,
    bool Wrap76 = false,
    bool IgnoreInvalid = false);

/// <summary>The outcome of one conversion; one of the nested records.</summary>
public abstract record ConvertResult
{
    private ConvertResult()
    {
    }

    public TimeSpan Elapsed { get; init; }

    /// <summary>Nothing to convert yet.</summary>
    public sealed record None : ConvertResult;

    /// <param name="Output">The Base64 text.</param>
    /// <param name="Source">The bytes that were encoded (for "As data URI").</param>
    /// <param name="MimeType">For a data URI: the file's type, or text/plain with its charset.</param>
    /// <param name="Lines">Lines in <paramref name="Output"/>.</param>
    /// <param name="RoundTrip">Decoding <paramref name="Output"/> again gave back <paramref name="Source"/>.</param>
    public sealed record Encoded(string Output, byte[] Source, string MimeType, int Lines, bool RoundTrip) : ConvertResult;

    /// <param name="Decode">Bytes and what the input looked like.</param>
    /// <param name="Sniff">What the bytes are.</param>
    /// <param name="InputBytes">Size of the input text in UTF-8.</param>
    public sealed record Decoded(DecodeResult.Ok Decode, SniffResult Sniff, long InputBytes) : ConvertResult;

    /// <param name="Error"><see cref="DecodeResult.InvalidChar"/> or <see cref="DecodeResult.InvalidLength"/>.</param>
    public sealed record Failed(DecodeResult Error) : ConvertResult;

    public static ConvertResult Empty { get; } = new None();
}

/// <summary>Runs one encode or decode as the page needs it: result, sniffed type, round-trip check and timing.</summary>
public static class Base64Converter
{
    public const string TextMimeUtf8 = "text/plain;charset=utf-8";

    // DEV NOTE: CancellationToken is Go's context.Context for cancellation only: the caller keeps the "cancel func"
    // (a CancellationTokenSource) and the callee polls the token. ThrowIfCancellationRequested is `if ctx.Err() != nil
    // { return ctx.Err() }`, except the error travels as an OperationCanceledException.
    public static ConvertResult Run(ConvertRequest request, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var result = request.Mode == Base64Mode.Encode ? Encode(request, ct) : Decode(request, ct);
        return result with { Elapsed = watch.Elapsed };
    }

    private static ConvertResult Encode(ConvertRequest request, CancellationToken ct)
    {
        byte[] source;
        string mime;
        if (request.Kind == Base64Kind.Text)
        {
            if (request.Text.Length == 0)
            {
                return ConvertResult.Empty;
            }

            source = Base64Codec.GetBytes(request.Text, request.TextEncoding);
            mime = request.TextEncoding switch
            {
                TextEncodingKind.Utf16Le => "text/plain;charset=utf-16le",
                TextEncodingKind.Latin1 => "text/plain;charset=iso-8859-1",
                _ => TextMimeUtf8,
            };
        }
        else
        {
            if (request.FileBytes is null)
            {
                return ConvertResult.Empty;
            }

            source = request.FileBytes;
            mime = string.IsNullOrEmpty(request.FileMimeType) ? ContentSniffer.Sniff(source).MimeType : request.FileMimeType;
        }

        ct.ThrowIfCancellationRequested();
        var options = request.Base64Url
            ? new EncodeOptions(Base64Alphabet.Url, Pad: false, request.Wrap76 ? 76 : null)
            : new EncodeOptions(Base64Alphabet.Standard, Pad: true, request.Wrap76 ? 76 : null);
        var output = Base64Codec.Encode(source, options);

        ct.ThrowIfCancellationRequested();
        // The check the footer reports: what we produced must decode to exactly what went in.
        var roundTrip = Base64Codec.Decode(output) is DecodeResult.Ok back && back.Bytes.AsSpan().SequenceEqual(source);
        var lines = output.Length == 0 ? 0 : output.AsSpan().Count('\n') + 1;
        return new ConvertResult.Encoded(output, source, mime, lines, roundTrip);
    }

    private static ConvertResult Decode(ConvertRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return ConvertResult.Empty;
        }

        var decoded = Base64Codec.Decode(request.Text, request.IgnoreInvalid);
        if (decoded is not DecodeResult.Ok ok)
        {
            return new ConvertResult.Failed(decoded);
        }

        ct.ThrowIfCancellationRequested();
        return new ConvertResult.Decoded(ok, ContentSniffer.Sniff(ok.Bytes), System.Text.Encoding.UTF8.GetByteCount(request.Text));
    }
}
