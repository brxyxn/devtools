using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace DevTools.Core.Base64;

/// <summary>Which 64 characters are used: <c>+ /</c> (RFC 4648 §4) or the URL-safe <c>- _</c> (§5).</summary>
public enum Base64Alphabet
{
    Standard,
    Url,
}

/// <summary>How text becomes bytes before it is encoded.</summary>
public enum TextEncodingKind
{
    Utf8,
    Utf16Le,
    Latin1,
}

/// <param name="Alphabet">Standard (<c>+ /</c>) or URL-safe (<c>- _</c>).</param>
/// <param name="Pad">End with <c>=</c> up to a multiple of four characters.</param>
/// <param name="WrapAt">Insert a line break every N characters (76 is the MIME style); null for one line.</param>
public sealed record EncodeOptions(Base64Alphabet Alphabet = Base64Alphabet.Standard, bool Pad = true, int? WrapAt = null);

/// <summary>What <see cref="Base64Codec.Decode"/> found. Exactly one of the nested records.</summary>
// DEV NOTE: an abstract record with nested sealed records is C#'s closest thing to a TypeScript discriminated union
// (`{ kind: "ok", ... } | { kind: "invalidChar", ... }`) or a Go `(value, err)` pair where the error has several
// shapes. Callers `switch` on the type: `result switch { DecodeResult.Ok ok => ..., DecodeResult.InvalidChar e => ... }`.
// Nothing here throws for bad input: a wrong character is an expected outcome, not an exception.
public abstract record DecodeResult
{
    private DecodeResult()
    {
    }

    /// <param name="Bytes">The decoded bytes.</param>
    /// <param name="Alphabet">Url when the input used <c>-</c> or <c>_</c>.</param>
    /// <param name="Padded">The input ended with <c>=</c>.</param>
    /// <param name="DataUriMimeType">"image/png" when the input started with <c>data:image/png;base64,</c>; else null.</param>
    /// <param name="IgnoredCount">Characters dropped because <c>ignoreInvalid</c> was set.</param>
    public sealed record Ok(byte[] Bytes, Base64Alphabet Alphabet, bool Padded, string? DataUriMimeType, int IgnoredCount) : DecodeResult
    {
        /// <summary>Length of the <c>data:…;base64,</c> prefix in the input (0 without one), for dimming it in the editor.</summary>
        public int DataUriPrefixLength { get; init; }

        /// <summary>Base64 characters decoded (no whitespace, padding or prefix).</summary>
        public int Base64CharCount { get; init; }
    }

    /// <param name="Line">1-based line of the character.</param>
    /// <param name="Column">1-based column, in UTF-16 code units, as the editor counts.</param>
    /// <param name="Offset">0-based index in the input string.</param>
    /// <param name="Character">The character that is not in either alphabet.</param>
    /// <param name="LooksLikeJwt">The input starts with <c>eyJ</c>: probably a JWT pasted whole.</param>
    public sealed record InvalidChar(int Line, int Column, int Offset, char Character, bool LooksLikeJwt) : DecodeResult;

    /// <param name="Base64CharCount">Characters left after cleanup; one more than a multiple of four.</param>
    public sealed record InvalidLength(int Base64CharCount) : DecodeResult;
}

/// <summary>Base64 encoding and a forgiving decoder. Pure: spans and strings in, results out.</summary>
public static class Base64Codec
{
    private const string DataUriScheme = "data:";

    // DEV NOTE: SearchValues<char> precomputes a lookup for "any of these characters"; span.IndexOfAnyExcept(...)
    // then scans with SIMD, 16–32 characters per step. Go's nearest is strings.IndexFunc, one rune at a time.
    private static readonly SearchValues<char> _alphabetChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/-_");

    private static readonly SearchValues<char> _urlChars = SearchValues.Create("-_");

    /// <summary>Encodes bytes. base64url is written without padding unless <see cref="EncodeOptions.Pad"/> asks for it.</summary>
    public static string Encode(ReadOnlySpan<byte> data, EncodeOptions options)
    {
        string encoded;
        if (options.Alphabet == Base64Alphabet.Url)
        {
            // DEV NOTE: Base64Url (.NET 9) is Go's base64.RawURLEncoding: URL alphabet, never any padding.
            encoded = Base64Url.EncodeToString(data);
            if (options.Pad && encoded.Length % 4 != 0)
            {
                encoded = encoded.PadRight(encoded.Length + 4 - (encoded.Length % 4), '=');
            }
        }
        else
        {
            encoded = Convert.ToBase64String(data);
            if (!options.Pad)
            {
                encoded = encoded.TrimEnd('=');
            }
        }

        return options.WrapAt is { } width && width > 0 ? Wrap(encoded, width) : encoded;
    }

    /// <summary>Encodes text after turning it into bytes with <paramref name="encoding"/>.</summary>
    public static string EncodeText(string text, TextEncodingKind encoding, EncodeOptions options) =>
        Encode(GetBytes(text, encoding), options);

    /// <summary>The bytes of <paramref name="text"/> in the chosen encoding, without a byte order mark.</summary>
    public static byte[] GetBytes(string text, TextEncodingKind encoding) => encoding switch
    {
        TextEncodingKind.Utf16Le => Encoding.Unicode.GetBytes(text),
        TextEncodingKind.Latin1 => Encoding.Latin1.GetBytes(text), // characters above U+00FF become '?'
        _ => Encoding.UTF8.GetBytes(text),
    };

    /// <summary><c>data:&lt;mime&gt;;base64,&lt;standard alphabet, padded&gt;</c>.</summary>
    public static string ToDataUri(ReadOnlySpan<byte> data, string mimeType) =>
        $"{DataUriScheme}{mimeType};base64,{Convert.ToBase64String(data)}";

    /// <summary>
    /// Decodes standard or URL-safe Base64, with or without padding, with any whitespace, and with an optional
    /// <c>data:&lt;mime&gt;;base64,</c> prefix. With <paramref name="ignoreInvalid"/> other characters are dropped and
    /// counted instead of stopping the decode.
    /// </summary>
    // DEV NOTE: Convert.TryFromBase64Chars only takes the standard alphabet with correct padding (Go has one encoder
    // per variant: StdEncoding, RawStdEncoding, URLEncoding, RawURLEncoding). So this method cleans the input into
    // one buffer first — whitespace out, - _ mapped to + /, padding rebuilt — and hands that to the framework.
    public static DecodeResult Decode(string input, bool ignoreInvalid = false)
    {
        var (prefixLength, mimeType) = ReadDataUriPrefix(input);
        var body = input.AsSpan(prefixLength);

        // Room for every character plus up to three '=' of rebuilt padding.
        var buffer = ArrayPool<char>.Shared.Rent(body.Length + 3);
        try
        {
            var count = 0;        // Base64 characters copied so far
            var padding = 0;      // '=' seen at the end
            var firstPad = -1;    // index (in body) of the first '=' of the current padding run
            var ignored = 0;
            var position = 0;

            while (position < body.Length)
            {
                var run = body[position..].IndexOfAnyExcept(_alphabetChars);
                var runLength = run < 0 ? body.Length - position : run;
                if (runLength > 0)
                {
                    if (padding > 0)
                    {
                        // Data after '=': the padding was not at the end, so it is the stray character.
                        if (!ignoreInvalid)
                        {
                            return Invalid(input, prefixLength + firstPad, buffer.AsSpan(0, count));
                        }

                        ignored += padding;
                        padding = 0;
                    }

                    body.Slice(position, runLength).CopyTo(buffer.AsSpan(count));
                    count += runLength;
                    position += runLength;
                }

                if (run < 0)
                {
                    break;
                }

                var c = body[position];
                if (c is ' ' or '\t' or '\r' or '\n' or '\f' or '\v')
                {
                    // Line breaks and spaces are how Base64 is wrapped in mail, PEM files and terminals.
                }
                else if (c == '=' && padding < 2 && count > 0)
                {
                    if (padding == 0)
                    {
                        firstPad = position;
                    }

                    padding++;
                }
                else if (ignoreInvalid)
                {
                    ignored++;
                }
                else
                {
                    return Invalid(input, prefixLength + position, buffer.AsSpan(0, count));
                }

                position++;
            }

            if (count % 4 == 1)
            {
                return new DecodeResult.InvalidLength(count);
            }

            var chars = buffer.AsSpan(0, count);
            var alphabet = chars.ContainsAny(_urlChars) ? Base64Alphabet.Url : Base64Alphabet.Standard;
            if (alphabet == Base64Alphabet.Url)
            {
                chars.Replace('-', '+');
                chars.Replace('_', '/');
            }

            var padded = count;
            while (padded % 4 != 0)
            {
                buffer[padded++] = '=';
            }

            var bytes = new byte[padded / 4 * 3];
            if (!Convert.TryFromBase64Chars(buffer.AsSpan(0, padded), bytes, out var written))
            {
                // Cannot happen after the cleanup above; kept so a framework change shows up as a result, not a crash.
                return new DecodeResult.InvalidLength(count);
            }

            if (written != bytes.Length)
            {
                Array.Resize(ref bytes, written);
            }

            return new DecodeResult.Ok(bytes, alphabet, padding > 0, mimeType, ignored)
            {
                DataUriPrefixLength = prefixLength,
                Base64CharCount = count,
            };
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Whether <paramref name="input"/> should be treated as Base64 when the tool has to guess (the first input in the
    /// empty state, a dropped text file): it decodes, has at least 8 Base64 characters, and has no spaces inside a
    /// line (so the sentence "hello world" is text, while wrapped Base64 still counts).
    /// </summary>
    public static bool LooksLikeBase64(string input)
    {
        var (prefixLength, mimeType) = ReadDataUriPrefix(input);
        var body = input.AsSpan(prefixLength).Trim();
        if (body.ContainsAny(' ', '\t'))
        {
            return false;
        }

        return Decode(input) is DecodeResult.Ok ok && (ok.Base64CharCount >= 8 || (mimeType is not null && ok.Base64CharCount > 0));
    }

    // "data:image/png;base64," at the start (leading whitespace allowed) → its length and "image/png".
    private static (int Length, string? MimeType) ReadDataUriPrefix(string input)
    {
        var start = 0;
        while (start < input.Length && char.IsWhiteSpace(input[start]))
        {
            start++;
        }

        var rest = input.AsSpan(start);
        if (!rest.StartsWith(DataUriScheme, StringComparison.OrdinalIgnoreCase))
        {
            return (0, null);
        }

        var comma = rest.IndexOf(',');
        // A real header is short; a comma far away means this is not a data URI header.
        if (comma < 0 || comma > 256)
        {
            return (0, null);
        }

        var header = rest[DataUriScheme.Length..comma];
        if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return (0, null);
        }

        var semicolon = header.IndexOf(';');
        var mime = header[..semicolon].Trim();
        // RFC 2397: a data URI without a media type is text/plain.
        return (start + comma + 1, mime.IsEmpty ? "text/plain" : mime.ToString().ToLowerInvariant());
    }

    private static DecodeResult.InvalidChar Invalid(string input, int offset, ReadOnlySpan<char> decodedSoFar)
    {
        var before = input.AsSpan(0, offset);
        var line = before.Count('\n') + 1;
        var column = offset - (before.LastIndexOf('\n') + 1) + 1;
        var jwt = decodedSoFar.StartsWith("eyJ", StringComparison.Ordinal) || input.AsSpan().TrimStart().StartsWith("eyJ", StringComparison.Ordinal);
        return new DecodeResult.InvalidChar(line, column, offset, input[offset], jwt);
    }

    private static string Wrap(string encoded, int width)
    {
        if (encoded.Length <= width)
        {
            return encoded;
        }

        var builder = new StringBuilder(encoded.Length + (encoded.Length / width) + 1);
        for (var i = 0; i < encoded.Length; i += width)
        {
            if (i > 0)
            {
                builder.Append('\n');
            }

            builder.Append(encoded, i, Math.Min(width, encoded.Length - i));
        }

        return builder.ToString();
    }
}
