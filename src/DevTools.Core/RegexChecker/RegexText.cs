using System.Globalization;
using System.Text.RegularExpressions;

namespace DevTools.Core.RegexChecker;

/// <summary>A flag chip: its letter, the <see cref="RegexOptions"/> member, and the tooltip.</summary>
public sealed record RegexFlag(RegexOptions Option, string Letter, string Name, string Tooltip);

/// <summary>The Regex Checker's wording and number formats, kept here so they are tested without a browser.</summary>
public static class RegexText
{
    /// <summary>The six flag chips, in the mockup's order.</summary>
    public static readonly IReadOnlyList<RegexFlag> Flags =
    [
        new(RegexOptions.IgnoreCase, "i", "IgnoreCase", "RegexOptions.IgnoreCase"),
        new(RegexOptions.Multiline, "m", "Multiline", "RegexOptions.Multiline — ^ and $ match at each line"),
        new(RegexOptions.Singleline, "s", "Singleline", "RegexOptions.Singleline — . matches \\n"),
        new(RegexOptions.ExplicitCapture, "n", "ExplicitCapture", "RegexOptions.ExplicitCapture — only named groups capture"),
        new(RegexOptions.IgnorePatternWhitespace, "x", "IgnorePatternWhitespace", "RegexOptions.IgnorePatternWhitespace — allow spaces and # comments"),
        new(RegexOptions.RightToLeft, "←", "RightToLeft", "RegexOptions.RightToLeft — search from the end of the text"),
    ];

    /// <summary>"100 ms", "250 ms", "1 s", "5 s".</summary>
    public static string Timeout(int ms) => ms % 1000 == 0
        ? (ms / 1000).ToString(CultureInfo.InvariantCulture) + " s"
        : ms.ToString(CultureInfo.InvariantCulture) + " ms";

    /// <summary>"0 matches", "1 match", "5 matches", "10,000+ matches" (more found than listed).</summary>
    public static string MatchCount(int listed, int total) =>
        total > listed ? $"{N(listed)}+ matches" : total == 1 ? "1 match" : $"{N(total)} matches";

    /// <summary>"✓ 5 matches · 0.3 ms".</summary>
    public static string OkStatus(RegexRunResult.Ok ok) => $"✓ {MatchCount(ok.Matches.Count, ok.TotalMatches)} · {Duration(ok.Elapsed)}";

    /// <summary>"Showing first 10,000 of 48,213".</summary>
    public static string Truncated(int listed, int total) => $"Showing first {N(listed)} of {N(total)}";

    /// <summary>"0.3 ms", "&lt;0.1 ms", "12 ms".</summary>
    public static string Duration(TimeSpan t) => t.TotalMilliseconds < 0.1 ? "<0.1 ms"
        : t.TotalMilliseconds < 10
        ? t.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms"
        : Math.Round(t.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";

    /// <summary>
    /// "Match timed out after 250 ms — catastrophic backtracking likely in (a+)+", or without a hint just
    /// "Match timed out after 250 ms".
    /// </summary>
    public static string TimeoutTitle(RegexRunResult.TimedOut timedOut)
    {
        var title = $"Match timed out after {Timeout((int)timedOut.Timeout.TotalMilliseconds)}";
        return timedOut.Hint is { } hint ? $"{title} — catastrophic backtracking likely in {hint.Fragment}" : title;
    }

    /// <summary>A group's column head: "key $1" for a named group, "$1" for an unnamed one.</summary>
    public static string GroupHead(GroupInfo group) => group.IsNamed ? $"{group.Name} ${N(group.Number)}" : $"${N(group.Number)}";

    /// <summary>"Restored pattern · last test text (3.2 MB) was too large to keep".</summary>
    public static string TooLargeToKeep(long chars) =>
        $"Restored pattern · last test text ({(chars / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture)} MB) was too large to keep";

    /// <summary>"5 lines · 244 chars".</summary>
    public static string TextStats(string text)
    {
        var lines = TextPositions.LineCount(text);
        return $"{N(lines)} {(lines == 1 ? "line" : "lines")} · {N(text.Length)} {(text.Length == 1 ? "char" : "chars")}";
    }

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
}

/// <summary>
/// Character offsets ↔ editor positions. .NET match indexes count <c>\r\n</c> as two chars; the editor counts lines.
/// </summary>
public sealed class TextPositions
{
    private readonly int[] _lineStarts;
    private readonly HashSet<int> _crlf = []; // line starts that follow a \r\n (two-char break)

    public TextPositions(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
                if (text[i] == '\n' && i > 0 && text[i - 1] == '\r')
                {
                    _crlf.Add(i + 1);
                }
            }
        }

        _lineStarts = [.. starts];
    }

    /// <summary>Lines the editor shows (an empty text is one line).</summary>
    public static int LineCount(string text) => new TextPositions(text)._lineStarts.Length;

    /// <summary>1-based line and column of a 0-based offset.</summary>
    public (int Line, int Column) At(int offset)
    {
        var i = Array.BinarySearch(_lineStarts, offset);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, offset - _lineStarts[line] + 1);
    }

    /// <summary>
    /// A range split into one piece per line (1-based line, start column, end column exclusive), for editors that
    /// style one line at a time. Line breaks inside the range are left out; an empty range gives nothing.
    /// </summary>
    public IEnumerable<(int Line, int Column, int EndColumn)> Pieces(int offset, int length)
    {
        if (length <= 0)
        {
            yield break;
        }

        var (line, column) = At(offset);
        var (endLine, endColumn) = At(offset + length);
        for (var l = line; l <= endLine; l++)
        {
            var from = l == line ? column : 1;
            // Up to the line break: the next line's start minus the break's own chars.
            var to = l == endLine ? endColumn : LineContentEnd(l);
            if (to > from)
            {
                yield return (l, from, to);
            }
        }
    }

    // 1-based column just past the last char of `line` (before its line break).
    private int LineContentEnd(int line)
    {
        var start = _lineStarts[line - 1];
        var next = _lineStarts[line];
        return next - start + 1 - BreakLength(start, next);
    }

    private int BreakLength(int start, int next) => next - start >= 2 && _crlf.Contains(next) ? 2 : 1;
}
