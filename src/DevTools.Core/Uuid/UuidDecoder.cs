using System.Globalization;

namespace DevTools.Core.Uuid;

/// <summary>Reads a pasted UUID in any common form and explains its bits; validates whole lists.</summary>
public static class UuidDecoder
{
    /// <summary>How many invalid entries <see cref="ValidateMany"/> lists.</summary>
    public const int MaxListedInvalid = 20;

    /// <summary>How many "is not a hex digit" clauses one error names before summing up the rest.</summary>
    private const int MaxNamedCharacters = 3;

    // Where the hyphens go in "D" form, counted in hex digits before them: 8-4-4-4-12.
    private static readonly int[] _hyphenAt = [8, 12, 16, 20];

    // v1 and v6 count 100 ns ticks from the start of the Gregorian calendar (RFC 9562 §5.1).
    private static readonly long _gregorianTicks = new DateTime(1582, 10, 15, 0, 0, 0, DateTimeKind.Utc).Ticks;

    // The largest 48-bit Unix ms that still fits in a DateTime (year 9999).
    private static readonly long _maxUnixMs = (DateTime.MaxValue - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond;

    /// <summary>
    /// Decodes <paramref name="input"/>: hyphenated or 32 digits, <c>{…}</c>, <c>"…"</c>, <c>Guid.Parse("…")</c>,
    /// <c>urn:uuid:…</c>, any case, surrounding whitespace.
    /// </summary>
    public static UuidDecodeResult Decode(string input)
    {
        var trimmed = input.AsSpan().Trim();
        Span<char> hex = stackalloc char[32];
        if (!TryRead(trimmed, hex, out var problems, out var digits))
        {
            return new UuidDecodeResult.Invalid(problems, digits);
        }

        for (var i = 0; i < hex.Length; i++)
        {
            hex[i] = char.ToLowerInvariant(hex[i]);
        }

        var value = Guid.ParseExact(hex, "N");
        var version = Nibble(hex[12]);
        var variant = Nibble(hex[16]) switch
        {
            < 0x8 => UuidVariant.Ncs,
            < 0xC => UuidVariant.Rfc9562,
            < 0xE => UuidVariant.Microsoft,
            _ => UuidVariant.Reserved,
        };

        var special = hex.IndexOfAnyExcept('0') < 0 ? UuidSpecial.Nil : hex.IndexOfAnyExcept('f') < 0 ? UuidSpecial.Max : UuidSpecial.None;
        if (special != UuidSpecial.None)
        {
            return new UuidDecodeResult.Ok(value, version, variant, null, "", null, null, special);
        }

        // DEV NOTE: the bits are read from the hex text, never from Guid.ToByteArray(): that one is mixed-endian (the
        // first three fields little-endian, a COM legacy), so bytes[0..6] would not be the timestamp. The "N" string
        // and ToByteArray(bigEndian: true) are in RFC order, like Go's uuid.UUID bytes or a JS string.
        UuidTimestamp? timestamp = null;
        string random = "", randA = "", randB = "";
        switch (version)
        {
            case 7:
                var ms = Hex(hex[..12]);
                timestamp = ms <= _maxUnixMs ? new UuidTimestamp(DateTime.UnixEpoch.AddMilliseconds(ms), ms) : null;
                (randA, randB) = (hex[13..16].ToString(), hex[17..].ToString());
                // rand_a (12 bits) then rand_b (the 62 bits after the two variant bits).
                random = (((UInt128)Hex(hex[13..16]) << 62) | RandB(hex)).ToString("x19", CultureInfo.InvariantCulture);
                break;

            case 1:
                // time_low (32 bits) · time_mid (16) · version · time_high (12): the low bits come first.
                timestamp = Gregorian((Hex(hex[13..16]) << 48) | (Hex(hex[8..12]) << 32) | Hex(hex[..8]));
                break;

            case 6:
                // v1's fields reordered high to low, so v6 UUIDs sort by time.
                timestamp = Gregorian((Hex(hex[..8]) << 28) | (Hex(hex[8..12]) << 12) | Hex(hex[13..16]));
                break;

            case 4:
                // Everything except the 4 version bits and the 2 variant bits: 48 + 12 + 62 = 122 bits.
                var bits = ((UInt128)Hex(hex[..12]) << 74) | ((UInt128)Hex(hex[13..16]) << 62) | RandB(hex);
                random = bits.ToString("x31", CultureInfo.InvariantCulture);
                break;
        }

        return new UuidDecodeResult.Ok(value, version, variant, timestamp, random,
            version == 7 ? randA : null, version == 7 ? randB : null, UuidSpecial.None);
    }

    /// <summary>
    /// Validates every non-empty line (<paramref name="csv"/> false) or CSV cell. A first CSV row made only of
    /// words (a header such as <c>id,name</c>) is skipped.
    /// </summary>
    public static BulkValidation ValidateMany(string text, bool csv)
    {
        int valid = 0, invalid = 0, line = 0;
        var listed = new List<(int, string, string)>();
        Span<char> hex = stackalloc char[32];
        var cells = new List<string>();

        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            line++;
            if (!csv)
            {
                Check(raw.Trim(), hex);
                continue;
            }

            cells.Clear();
            SplitCsv(raw, cells);
            if (line == 1 && cells.Count > 0 && cells.TrueForAll(IsWord))
            {
                continue; // header row
            }

            foreach (var cell in cells)
            {
                Check(cell.AsSpan().Trim(), hex);
            }
        }

        return new BulkValidation(valid, invalid, listed);

        void Check(ReadOnlySpan<char> entry, Span<char> buffer)
        {
            if (entry.IsEmpty)
            {
                return;
            }

            if (TryRead(entry, buffer, out var problems, out var digits))
            {
                valid++;
                return;
            }

            invalid++;
            if (listed.Count < MaxListedInvalid)
            {
                listed.Add((line, entry.ToString(), UuidText.ProblemSentence(problems)));
            }
        }
    }

    // A header cell: has a letter that cannot be a hex digit, and no digit at all.
    private static bool IsWord(string cell)
    {
        var s = cell.Trim();
        return s.Length > 0 && !s.Any(char.IsAsciiDigit) && s.Any(c => char.IsAsciiLetter(c) && !char.IsAsciiHexDigit(c));
    }

    // RFC 4180 cells: commas split, "…" quotes a cell, "" inside quotes is one quote. The quotes are kept on a cell
    // that has other text around them, so `"abc"x` is reported as typed.
    private static void SplitCsv(ReadOnlySpan<char> line, List<string> cells)
    {
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"' && cell.ToString().Trim().Length == 0)
            {
                cell.Clear();
                quoted = true;
            }
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
    }

    /// <summary>
    /// Reads the 32 hex digits of <paramref name="trimmed"/> into <paramref name="hex"/>, or explains why it cannot.
    /// Shared by <see cref="Decode"/> and <see cref="ValidateMany"/>; allocates only for an invalid value.
    /// </summary>
    private static bool TryRead(ReadOnlySpan<char> trimmed, Span<char> hex, out List<UuidProblem> problems, out int digits)
    {
        problems = null!;
        digits = 0;
        if (trimmed.IsEmpty)
        {
            problems = [new UuidProblem(null, null, "the value is empty")];
            return false;
        }

        var (start, length) = Unwrap(trimmed);
        var body = trimmed.Slice(start, length);

        var badCount = 0;
        var hexCount = 0;
        var hyphenCount = 0;
        var misplacedHyphen = -1; // 1-based position of the first hyphen not where 8-4-4-4-12 puts one
        List<UuidProblem>? found = null;

        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            var position = start + i + 1;
            if (c == '-')
            {
                if (hyphenCount >= _hyphenAt.Length || _hyphenAt[hyphenCount] != digits)
                {
                    misplacedHyphen = misplacedHyphen < 0 ? position : misplacedHyphen;
                }

                hyphenCount++;
                continue;
            }

            digits++;
            if (char.IsAsciiHexDigit(c))
            {
                if (hexCount < hex.Length)
                {
                    hex[hexCount] = c;
                }

                hexCount++;
                continue;
            }

            badCount++;
            if (badCount <= MaxNamedCharacters)
            {
                (found ??= []).Add(new UuidProblem(position, c, $"Character {position} “{c}” is not a hex digit"));
            }
        }

        if (badCount > MaxNamedCharacters)
        {
            var more = badCount - MaxNamedCharacters;
            found!.Add(new UuidProblem(null, null, $"{more} more {(more == 1 ? "character is" : "characters are")} not hex digits"));
        }

        if (digits != 32)
        {
            (found ??= []).Add(new UuidProblem(null, null, $"the value has {digits} hex {(digits == 1 ? "digit" : "digits")} — a UUID needs 32 (8-4-4-4-12)"));
        }
        else if (hyphenCount > 0 && misplacedHyphen > 0)
        {
            (found ??= []).Add(new UuidProblem(misplacedHyphen, '-', $"Character {misplacedHyphen} “-” is out of place — hyphens split a UUID 8-4-4-4-12"));
        }
        else if (hyphenCount is > 0 and < 4)
        {
            (found ??= []).Add(new UuidProblem(null, null, "some hyphens are missing — use all four (8-4-4-4-12) or none"));
        }

        if (found is not null)
        {
            problems = found;
            return false;
        }

        return true;
    }

    /// <summary>Strips <c>urn:uuid:</c>, <c>Guid.Parse("…")</c>, <c>{…}</c> and quotes; returns the body's range in <paramref name="s"/>.</summary>
    private static (int Start, int Length) Unwrap(ReadOnlySpan<char> s)
    {
        int start = 0, end = s.Length;
        for (var pass = 0; pass < 4; pass++)
        {
            var body = s[start..end];
            if (body.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase))
            {
                start += 9;
            }
            else if (body.StartsWith("Guid.Parse(\"", StringComparison.Ordinal) && body.EndsWith("\")", StringComparison.Ordinal) && body.Length >= 14)
            {
                (start, end) = (start + 12, end - 2);
            }
            else if (body.Length >= 2 && (body[0], body[^1]) is ('{', '}') or ('"', '"') or ('\'', '\'') or ('(', ')'))
            {
                (start, end) = (start + 1, end - 1);
            }
            else
            {
                break;
            }
        }

        return (start, end - start);
    }

    private static UuidTimestamp Gregorian(long ticks) => new(new DateTime(_gregorianTicks + ticks, DateTimeKind.Utc), null);

    private static ulong RandB(ReadOnlySpan<char> hex) => UHex(hex[16..]) & 0x3FFF_FFFF_FFFF_FFFF;

    // Up to 15 digits (60 bits) always fit in a long.
    private static long Hex(ReadOnlySpan<char> digits) => (long)UHex(digits);

    private static ulong UHex(ReadOnlySpan<char> digits) => ulong.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private static int Nibble(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
}
