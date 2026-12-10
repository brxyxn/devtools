namespace DevTools.Core.JsonViewer;

/// <summary>How a piece of a row's text is drawn.</summary>
public enum SegmentStyle
{
    Plain,

    /// <summary>An escape inside a string (<c>\n</c>, <c>\"</c>, <c>é</c>): keyword colour.</summary>
    Escape,

    /// <summary>A search hit: <c>&lt;mark&gt;</c>.</summary>
    Mark,
}

/// <summary>One piece of a row's key or value.</summary>
public readonly record struct RowSegment(string Text, SegmentStyle Style);

/// <summary>Splits a row's key or value into plain text, escapes and search hits.</summary>
public static class RowText
{
    /// <summary>
    /// The value as the row shows it: the source text, cut at <see cref="ViewerText.MaxRowValueChars"/> chars
    /// (with "…"), never decoded.
    /// </summary>
    public static string Clip(ReadOnlySpan<char> raw) =>
        raw.Length <= ViewerText.MaxRowValueChars ? raw.ToString() : string.Concat(raw[..ViewerText.MaxRowValueChars], "…");

    /// <summary>
    /// Segments of <paramref name="text"/>: escapes (only when <paramref name="escapes"/>, i.e. a string's source)
    /// and case-insensitive hits of <paramref name="query"/> in the text between them.
    /// </summary>
    public static IReadOnlyList<RowSegment> Segments(string text, bool escapes, string? query)
    {
        var list = new List<RowSegment>();
        var start = 0;
        if (escapes)
        {
            for (var i = 0; i < text.Length - 1; i++)
            {
                if (text[i] != '\\')
                {
                    continue;
                }

                var length = text[i + 1] == 'u' ? Math.Min(6, text.Length - i) : 2;
                AddMarked(list, text[start..i], query);
                list.Add(new RowSegment(text.Substring(i, length), SegmentStyle.Escape));
                start = i + length;
                i += length - 1;
            }
        }

        AddMarked(list, text[start..], query);
        return list;
    }

    private static void AddMarked(List<RowSegment> list, string text, string? query)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (string.IsNullOrEmpty(query))
        {
            list.Add(new RowSegment(text, SegmentStyle.Plain));
            return;
        }

        var pos = 0;
        while (pos < text.Length)
        {
            var hit = text.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase);
            if (hit < 0)
            {
                break;
            }

            if (hit > pos)
            {
                list.Add(new RowSegment(text[pos..hit], SegmentStyle.Plain));
            }

            list.Add(new RowSegment(text.Substring(hit, query.Length), SegmentStyle.Mark));
            pos = hit + query.Length;
        }

        if (pos < text.Length)
        {
            list.Add(new RowSegment(text[pos..], SegmentStyle.Plain));
        }
    }
}
