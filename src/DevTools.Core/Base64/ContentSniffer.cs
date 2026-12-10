using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;

namespace DevTools.Core.Base64;

/// <param name="MimeType">"application/pdf", "image/png", "text/plain", "application/octet-stream" …</param>
/// <param name="Extension">With the dot: ".pdf", ".png", ".txt", ".bin".</param>
/// <param name="Reason">What gave it away, for "extension detected from …": "%PDF header", "PNG signature".</param>
/// <param name="Image">Format, size and transparency when the bytes are an image.</param>
/// <param name="PdfPageCount">Pages counted in a PDF; null when not a PDF or when its page objects are compressed.</param>
public sealed record SniffResult(string MimeType, string Extension, string Reason, ImageInfo? Image, int? PdfPageCount)
{
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);

    public bool IsPdf => MimeType == "application/pdf";

    public bool IsText => MimeType == "text/plain";
}

/// <param name="Format">"PNG", "JPEG", "GIF", "WebP", "SVG".</param>
/// <param name="Width">Pixels; 0 when unknown (SVG).</param>
/// <param name="Height">Pixels; 0 when unknown (SVG).</param>
/// <param name="HasAlpha">The format carries transparency in this file.</param>
public sealed record ImageInfo(string Format, int Width, int Height, bool HasAlpha);

/// <summary>Works out what decoded bytes are from their first bytes ("magic numbers"), like Go's <c>http.DetectContentType</c>.</summary>
public static class ContentSniffer
{
    private static readonly SniffResult _binary = new("application/octet-stream", ".bin", "unknown content", null, null);

    public static SniffResult Sniff(ReadOnlySpan<byte> bytes)
    {
        // DEV NOTE: "%PDF"u8 is a UTF-8 string literal: a ReadOnlySpan<byte> baked into the assembly, no allocation.
        // Go writes []byte("%PDF"); TypeScript would need new TextEncoder().encode("%PDF").
        if (bytes.StartsWith("%PDF"u8))
        {
            var pages = CountPdfPages(bytes);
            return new SniffResult("application/pdf", ".pdf", "%PDF header", null, pages > 0 ? pages : null);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]))
        {
            return new SniffResult("image/png", ".png", "PNG signature", ReadPng(bytes), null);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return new SniffResult("image/jpeg", ".jpg", "JPEG signature", ReadJpeg(bytes), null);
        }

        if (bytes.StartsWith("GIF8"u8))
        {
            return new SniffResult("image/gif", ".gif", "GIF8 header", ReadGif(bytes), null);
        }

        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
        {
            return new SniffResult("image/webp", ".webp", "RIFF…WEBP header", ReadWebP(bytes), null);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]))
        {
            return new SniffResult("application/zip", ".zip", "PK header", null, null);
        }

        if (!IsText(bytes))
        {
            return _binary;
        }

        return LooksLikeSvg(bytes)
            ? new SniffResult("image/svg+xml", ".svg", "<svg> element", new ImageInfo("SVG", 0, 0, true), null)
            : new SniffResult("text/plain", ".txt", "valid UTF-8 text", null, null);
    }

    /// <summary>Valid UTF-8 without the control bytes that only binary files have.</summary>
    public static bool IsText(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            // Tab, line feed, form feed, carriage return and ESC (ANSI colours) appear in text; other C0 controls do not.
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0C or 0x0D or 0x1B))
            {
                return false;
            }
        }

        return Utf8.IsValid(bytes);
    }

    // Counts "/Type /Page" objects. "/Type /Pages" (the page tree) and "/Type /PageLabels" must not count.
    private static int CountPdfPages(ReadOnlySpan<byte> bytes)
    {
        var count = 0;
        var rest = bytes;
        while (true)
        {
            var at = rest.IndexOf("/Type"u8);
            if (at < 0)
            {
                return count;
            }

            rest = rest[(at + 5)..];
            var i = 0;
            while (i < rest.Length && rest[i] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
            {
                i++;
            }

            if (rest[i..].StartsWith("/Page"u8) && (i + 5 >= rest.Length || !char.IsAsciiLetter((char)rest[i + 5])))
            {
                count++;
            }
        }
    }

    // IHDR is always the first chunk: width and height (big-endian) at 16 and 20, colour type at 25.
    private static ImageInfo? ReadPng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 26 || !bytes[12..16].SequenceEqual("IHDR"u8))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        var colourType = bytes[25];
        // 4 = grey + alpha, 6 = RGBA. Other types are transparent only with a tRNS chunk before the image data.
        var alpha = colourType is 4 or 6 || HasPngChunkBeforeData(bytes, "tRNS"u8);
        return new ImageInfo("PNG", width, height, alpha);
    }

    private static bool HasPngChunkBeforeData(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> type)
    {
        var position = 8;
        while (position + 8 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[position..]);
            var chunk = bytes.Slice(position + 4, 4);
            if (chunk.SequenceEqual(type))
            {
                return true;
            }

            if (chunk.SequenceEqual("IDAT"u8) || length > int.MaxValue)
            {
                return false;
            }

            position += 12 + (int)length; // length + type + data + CRC
        }

        return false;
    }

    // Walks the segments to the start-of-frame marker (SOF0…SOF15, except the DHT/JPG/DAC markers in that range).
    private static ImageInfo? ReadJpeg(ReadOnlySpan<byte> bytes)
    {
        var position = 2;
        while (position + 4 <= bytes.Length)
        {
            if (bytes[position] != 0xFF)
            {
                return null;
            }

            var marker = bytes[position + 1];
            if (marker == 0xFF)
            {
                position++; // fill byte
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                position += 2; // markers without a length
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(position + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (position + 9 > bytes.Length)
                {
                    return null;
                }

                var height = BinaryPrimitives.ReadUInt16BigEndian(bytes[(position + 5)..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(bytes[(position + 7)..]);
                return new ImageInfo("JPEG", width, height, false);
            }

            position += 2 + length;
        }

        return null;
    }

    private static ImageInfo? ReadGif(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 13)
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]);
        return new ImageInfo("GIF", width, height, GifHasTransparency(bytes));
    }

    // The first frame's graphic control extension (21 F9 04 flags …) has a "transparent colour" flag in bit 0.
    private static bool GifHasTransparency(ReadOnlySpan<byte> bytes)
    {
        var flags = bytes[10];
        var position = 13 + ((flags & 0x80) != 0 ? 3 * (1 << ((flags & 0x07) + 1)) : 0);
        while (position + 3 < bytes.Length && bytes[position] == 0x21)
        {
            if (bytes[position + 1] == 0xF9)
            {
                return (bytes[position + 3] & 0x01) != 0;
            }

            position += 2;
            while (position < bytes.Length && bytes[position] != 0)
            {
                position += bytes[position] + 1; // sub-blocks: length byte, then data
            }

            position++;
        }

        return false;
    }

    // Three kinds of WebP: VP8X (extended header), "VP8 " (lossy) and VP8L (lossless).
    private static ImageInfo? ReadWebP(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 30)
        {
            return null;
        }

        var chunk = bytes[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            var alpha = (bytes[20] & 0x10) != 0;
            var width = 1 + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16));
            var height = 1 + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
            return new ImageInfo("WebP", width, height, alpha);
        }

        if (chunk.SequenceEqual("VP8 "u8))
        {
            var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..]) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]) & 0x3FFF;
            return new ImageInfo("WebP", width, height, false);
        }

        if (chunk.SequenceEqual("VP8L"u8) && bytes[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..]);
            var width = 1 + (int)(bits & 0x3FFF);
            var height = 1 + (int)((bits >> 14) & 0x3FFF);
            return new ImageInfo("WebP", width, height, ((bits >> 28) & 1) != 0);
        }

        return null;
    }

    // "<svg" first, or "<?xml" / a comment / a doctype first and "<svg" soon after.
    private static bool LooksLikeSvg(ReadOnlySpan<byte> bytes)
    {
        var head = Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 4096)]).AsSpan().TrimStart("﻿ \t\r\n");
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<!--", StringComparison.Ordinal) || head.StartsWith("<!DOCTYPE svg", StringComparison.OrdinalIgnoreCase))
            && head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }
}
