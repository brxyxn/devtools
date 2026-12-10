using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevTools.Core.RegexChecker;

/// <summary>
/// Runs a pattern on the real <c>System.Text.RegularExpressions</c> engine and maps every outcome to a
/// <see cref="RegexRunResult"/>: matches, a syntax error, or a match timeout.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a timeout guard.</b> .NET's default engine backtracks, like JavaScript's and PCRE. That is what makes
/// lookbehind <c>(?&lt;=…)</c>, backreferences <c>\1</c>, atomic and balancing groups possible — and what lets a
/// pattern such as <c>^(a+)+$</c> try exponentially many ways to split a string before failing. Go's
/// <c>regexp</c> (RE2) cannot blow up like that, because it runs in linear time, and pays for it by having no
/// backreferences or lookarounds. The match timeout makes the engine throw <see cref="RegexMatchTimeoutException"/>
/// instead of keeping a CPU core busy, and <see cref="RegexOptions.NonBacktracking"/> (.NET 7+) is the RE2-like
/// engine, with RE2's limits.
/// </para>
/// </remarks>
public static class RegexRunner
{
    /// <summary>Longest pattern run.</summary>
    public const int MaxPatternLength = 10_000;

    private static readonly Regex _parseMessagePrefix = new(@"^Invalid pattern '.*' at offset \d+\.\s*", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>Runs <paramref name="request"/> once, synchronously (call it on a thread-pool thread).</summary>
    /// <param name="request">Pattern, text, options, timeout and replacement.</param>
    /// <param name="ct">Checked between matches, so a newer run can stop an older one early.</param>
    public static RegexRunResult Run(RegexRequest request, CancellationToken ct = default)
    {
        var pattern = request.Pattern;
        if (pattern.Length > MaxPatternLength)
        {
            return new RegexRunResult.SyntaxError(MaxPatternLength, pattern.Length - MaxPatternLength, null,
                $"The pattern is longer than {MaxPatternLength.ToString("N0", CultureInfo.InvariantCulture)} characters.");
        }

        var started = Stopwatch.GetTimestamp();
        Regex regex;
        try
        {
            regex = new Regex(pattern, request.Options, request.Timeout);
        }
        catch (RegexParseException e)
        {
            return MapParseError(pattern, e);
        }
        catch (NotSupportedException e)
        {
            // NonBacktracking refuses backreferences, lookarounds, atomic groups … with a NotSupportedException.
            return new RegexRunResult.SyntaxError(0, pattern.Length, null, e.Message);
        }
        catch (ArgumentOutOfRangeException) when (request.Options.HasFlag(RegexOptions.NonBacktracking))
        {
            return new RegexRunResult.SyntaxError(0, pattern.Length, null,
                "RegexOptions.NonBacktracking can't be combined with RightToLeft or ECMAScript.");
        }

        var numbers = regex.GetGroupNumbers().Where(n => n != 0).ToArray();
        var groups = numbers.Select(n =>
        {
            var name = regex.GroupNameFromNumber(n);
            return new GroupInfo(n, name, name != n.ToString(CultureInfo.InvariantCulture));
        }).ToList();

        var matches = new List<MatchInfo>();
        var replacements = request.Replacement is null ? null : new List<(int Index, int Length, string Text)>();
        var total = 0;
        try
        {
            for (var m = regex.Match(request.Input); m.Success; m = m.NextMatch())
            {
                ct.ThrowIfCancellationRequested();
                total++;
                if (matches.Count < request.MaxMatches)
                {
                    var captures = new CaptureInfo?[numbers.Length];
                    for (var i = 0; i < numbers.Length; i++)
                    {
                        var g = m.Groups[numbers[i]];
                        captures[i] = g.Success ? new CaptureInfo(g.Index, g.Length, g.Value) : null;
                    }

                    matches.Add(new MatchInfo(m.Index, m.Length, m.Value, captures));
                }

                replacements?.Add((m.Index, m.Length, m.Result(request.Replacement!)));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new RegexRunResult.TimedOut(request.Timeout, FindNestedQuantifier(pattern));
        }

        string? replaced = null;
        var spans = new List<(int Start, int Length)>();
        if (replacements is not null)
        {
            // RightToLeft finds matches from the end; the replaced text is still assembled left to right.
            if (request.Options.HasFlag(RegexOptions.RightToLeft))
            {
                replacements.Reverse();
            }

            var sb = new StringBuilder(request.Input.Length);
            var last = 0;
            foreach (var (index, length, text) in replacements)
            {
                sb.Append(request.Input, last, index - last);
                spans.Add((sb.Length, text.Length));
                sb.Append(text);
                last = index + length;
            }

            sb.Append(request.Input, last, request.Input.Length - last);
            replaced = sb.ToString();
        }

        return new RegexRunResult.Ok(groups, matches, total, replaced, spans, Stopwatch.GetElapsedTime(started));
    }

    // ---- syntax errors ----------------------------------------------------------------------------------------

    private static RegexRunResult.SyntaxError MapParseError(string pattern, RegexParseException e)
    {
        // .NET reports a missing ')' at the end of the pattern; pointing at the '(' that was never closed helps more.
        if (e.Error == RegexParseError.InsufficientClosingParentheses && PatternScanner.LastUnclosedGroup(pattern) is { } open)
        {
            var opener = PatternScanner.GroupOpener(pattern, open);
            return new RegexRunResult.SyntaxError(open, opener.Length, e.Error,
                $"Unterminated {opener} group at position {open} — add a closing ).");
        }

        var description = _parseMessagePrefix.Replace(e.Message, "").Trim().TrimEnd('.');
        return new RegexRunResult.SyntaxError(e.Offset, 1, e.Error, $"{description} at position {e.Offset}.");
    }

    // ---- outputs ----------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>new Regex(@"…", RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromMilliseconds(250))</c>: a
    /// verbatim string (quotes doubled), the options, and the timeout (whole seconds as <c>FromSeconds</c>).
    /// </summary>
    public static string ToCSharp(string pattern, RegexOptions options, TimeSpan timeout)
    {
        var ms = (long)timeout.TotalMilliseconds;
        var time = ms % 1000 == 0 && ms > 0
            ? $"TimeSpan.FromSeconds({(ms / 1000).ToString(CultureInfo.InvariantCulture)})"
            : $"TimeSpan.FromMilliseconds({ms.ToString(CultureInfo.InvariantCulture)})";
        return $"new Regex(@\"{pattern.Replace("\"", "\"\"", StringComparison.Ordinal)}\", {OptionsToCSharp(options)}, {time})";
    }

    /// <summary><c>RegexOptions.None</c> or <c>RegexOptions.IgnoreCase | RegexOptions.Multiline</c>, in enum order.</summary>
    public static string OptionsToCSharp(RegexOptions options)
    {
        // DEV NOTE: Enum.GetValues<T>() lists a [Flags] enum's members, like iterating a TS const enum's values.
        var names = Enum.GetValues<RegexOptions>()
            .Where(f => f != RegexOptions.None && options.HasFlag(f))
            .Select(f => "RegexOptions." + f)
            .ToList();
        return names.Count == 0 ? "RegexOptions.None" : string.Join(" | ", names);
    }

    /// <summary>
    /// The listed matches as RFC 4180 CSV (CRLF line ends): <c>#,Match,Index,Length</c>, then one column per group,
    /// headed by its name (<c>key</c>) or number (<c>$1</c>). A group that did not take part is an empty cell.
    /// </summary>
    public static string MatchesToCsv(RegexRunResult.Ok result)
    {
        var sb = new StringBuilder();
        IEnumerable<string> header = ["#", "Match", "Index", "Length", .. result.Groups.Select(g => g.IsNamed ? g.Name : "$" + g.Number.ToString(CultureInfo.InvariantCulture))];
        sb.Append(string.Join(',', header.Select(Csv))).Append("\r\n");
        for (var i = 0; i < result.Matches.Count; i++)
        {
            var m = result.Matches[i];
            IEnumerable<string> row =
            [
                (i + 1).ToString(CultureInfo.InvariantCulture), m.Value,
                m.Index.ToString(CultureInfo.InvariantCulture), m.Length.ToString(CultureInfo.InvariantCulture),
                .. m.Groups.Select(g => g?.Value ?? ""),
            ];
            sb.Append(string.Join(',', row.Select(Csv))).Append("\r\n");
        }

        return sb.ToString();
    }

    private static string Csv(string field) =>
        field.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : field;

    // ---- catastrophic backtracking hint -----------------------------------------------------------------------

    /// <summary>
    /// The first group whose body ends in an unbounded quantifier and that is itself repeated without bound:
    /// <c>(X+)+</c>, <c>(X*)*</c>, <c>(X+)*</c>, <c>(X*)+</c> and the <c>{n,}</c> forms. Null when there is none.
    /// </summary>
    public static BacktrackingHint? FindNestedQuantifier(string pattern)
    {
        BacktrackingHint? first = null;
        foreach (var (open, close) in PatternScanner.Groups(pattern))
        {
            if (first is not null && open > first.Start)
            {
                continue;
            }

            if (PatternScanner.BodyStart(pattern, open) is not { } bodyStart)
            {
                continue; // lookarounds, atomic groups, comments, conditionals
            }

            var outer = PatternScanner.UnboundedQuantifierAt(pattern, close + 1);
            if (outer is null)
            {
                continue;
            }

            var body = pattern[bodyStart..close];
            if (PatternScanner.HasTopLevelAlternation(body) || PatternScanner.TrailingUnboundedQuantifier(body) is not { } inner)
            {
                continue;
            }

            // The inner quantifier must repeat the whole body: in (ab+)+ it repeats only the b, and every round must
            // start with an a, so there is nothing ambiguous to backtrack over.
            var atom = body[..^inner.Length];
            if (!PatternScanner.IsSingleAtom(atom))
            {
                continue;
            }

            var end = close + 1 + outer.Length;
            first = new BacktrackingHint(open, end - open, pattern[open..end], $"(?>{body}){outer}", Simplify(atom, inner, outer));
        }

        return first;
    }

    // (X+)+ matches the same strings as X+: X repeated at least (inner minimum × outer minimum) times. With an outer
    // minimum of 0 and an inner one above 1 ((X{2,})*: none, or two or more) there is no single-quantifier form.
    private static string? Simplify(string atom, string inner, string outer)
    {
        static int Min(string quantifier) => quantifier.TrimEnd('?') switch
        {
            "+" => 1,
            "*" => 0,
            var range => int.Parse(range[1..^2], CultureInfo.InvariantCulture),
        };

        var (innerMin, outerMin) = (Min(inner), Min(outer));
        if (outerMin == 0 && innerMin > 1)
        {
            return null;
        }

        var min = (long)innerMin * outerMin;
        return atom + (min switch
        {
            0 => "*",
            1 => "+",
            _ => "{" + min.ToString(CultureInfo.InvariantCulture) + ",}",
        });
    }
}
