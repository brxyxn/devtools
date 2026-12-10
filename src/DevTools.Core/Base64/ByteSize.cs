using System.Globalization;
using System.Text;

namespace DevTools.Core.Base64;

/// <summary>Sizes as the tool shows them: 1024-based, one decimal.</summary>
public static class ByteSize
{
    /// <summary>"0 B", "94 B", "7.2 KB", "50.0 MB".</summary>
    public static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>"190,872": thousands separators the same on every machine.</summary>
    public static string Thousands(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>"0.75×": output size over input size; "–" when there is no input.</summary>
    public static string Ratio(long inputBytes, long outputBytes) =>
        inputBytes == 0 ? "–" : (outputBytes / (double)inputBytes).ToString("0.00", CultureInfo.InvariantCulture) + "×";
}

/// <summary>The Hex view: offset, sixteen bytes in hex, the same bytes as ASCII.</summary>
public static class HexDump
{
    /// <summary>Bytes rendered at most; the view says "Showing first 64 KB of N" beyond that.</summary>
    public const int MaxBytes = 64 * 1024;

    private const string Digits = "0123456789abcdef";

    /// <summary><c>00000000  25 50 44 46 2d 31 2e 37  0a 25 e2 e3 cf d3 0a 31  |%PDF-1.7.%.....1|</c></summary>
    public static string Format(ReadOnlySpan<byte> bytes, int maxBytes = MaxBytes)
    {
        var shown = bytes[..Math.Min(bytes.Length, maxBytes)];
        // DEV NOTE: StringBuilder is Go's strings.Builder; giving it the final size up front avoids regrowing.
        var builder = new StringBuilder(((shown.Length / 16) + 1) * 79);
        for (var offset = 0; offset < shown.Length; offset += 16)
        {
            var row = shown.Slice(offset, Math.Min(16, shown.Length - offset));
            if (offset > 0)
            {
                builder.Append('\n');
            }

            builder.Append(offset.ToString("x8", CultureInfo.InvariantCulture)).Append("  ");
            for (var i = 0; i < 16; i++)
            {
                if (i < row.Length)
                {
                    builder.Append(Digits[row[i] >> 4]).Append(Digits[row[i] & 0x0F]);
                }
                else
                {
                    builder.Append("  ");
                }

                builder.Append(i == 7 ? "  " : " ");
            }

            builder.Append(" |");
            foreach (var b in row)
            {
                builder.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }

            builder.Append('|');
        }

        return builder.ToString();
    }
}
