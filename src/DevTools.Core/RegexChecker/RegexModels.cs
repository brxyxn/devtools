using System.Text.RegularExpressions;

// DEV NOTE: the folder and namespace are RegexChecker, not Regex: a namespace called DevTools.Core.Regex would make
// every `Regex` inside DevTools.Core resolve to the namespace instead of System.Text.RegularExpressions.Regex.
namespace DevTools.Core.RegexChecker;

/// <summary>One run: pattern, test text, options and match timeout, and an optional replacement.</summary>
/// <param name="Pattern">.NET pattern syntax.</param>
/// <param name="Input">The test text, line ends as they are.</param>
/// <param name="Options">Flags passed to the engine.</param>
/// <param name="Timeout">The match timeout guard.</param>
/// <param name="Replacement">.NET substitution syntax (<c>$1</c>, <c>${name}</c>, <c>$$</c> …); null skips the replace preview.</param>
/// <param name="MaxMatches">Matches listed in the result; every match is still counted and replaced.</param>
public sealed record RegexRequest(string Pattern, string Input, RegexOptions Options, TimeSpan Timeout,
                                  string? Replacement = null, int MaxMatches = 10_000);

/// <summary>What a run produced: matches, a syntax error, or a timeout. User mistakes are values, not exceptions.</summary>
// DEV NOTE: an abstract record with sealed nested records is C#'s closest thing to a TypeScript discriminated union
// (`type Result = Ok | SyntaxError | TimedOut`); callers `switch` on the type, as Go code would with a type switch.
public abstract record RegexRunResult
{
    /// <param name="Groups">Capturing groups except group 0, in .NET's numbering order.</param>
    /// <param name="Matches">The first <see cref="RegexRequest.MaxMatches"/> matches, in the engine's order.</param>
    /// <param name="TotalMatches">All matches, listed or not.</param>
    /// <param name="Replaced">The replaced text, or null when no replacement was asked for.</param>
    /// <param name="ReplacedSpans">Where each match's replacement text sits in <paramref name="Replaced"/>.</param>
    /// <param name="Elapsed">Construction and matching time.</param>
    public sealed record Ok(IReadOnlyList<GroupInfo> Groups, IReadOnlyList<MatchInfo> Matches, int TotalMatches,
                            string? Replaced, IReadOnlyList<(int Start, int Length)> ReplacedSpans,
                            TimeSpan Elapsed) : RegexRunResult;

    /// <param name="Position">0-based character offset into the pattern.</param>
    /// <param name="Length">Characters to underline from <paramref name="Position"/> (at least 1 when the pattern is not empty).</param>
    /// <param name="Code">The parser's error, or null for errors that do not come from the parser (NonBacktracking, length limit).</param>
    /// <param name="Message">"Unterminated (?&lt;name&gt; group at position 4 — add a closing )."</param>
    public sealed record SyntaxError(int Position, int Length, RegexParseError? Code, string Message) : RegexRunResult;

    /// <param name="Timeout">The guard that fired.</param>
    /// <param name="Hint">The nested quantifier that probably caused it, or null when none was found.</param>
    public sealed record TimedOut(TimeSpan Timeout, BacktrackingHint? Hint) : RegexRunResult;
}

/// <summary>A capturing group: <c>(1, "1", false)</c> or <c>(2, "num", true)</c>.</summary>
public sealed record GroupInfo(int Number, string Name, bool IsNamed);

/// <summary>One match; <see cref="Groups"/> is in the order of <see cref="RegexRunResult.Ok.Groups"/>, null when a group did not take part.</summary>
public sealed record MatchInfo(int Index, int Length, string Value, IReadOnlyList<CaptureInfo?> Groups);

/// <summary>A group's (last) capture within a match.</summary>
public sealed record CaptureInfo(int Index, int Length, string Value);

/// <summary>
/// A nested quantifier such as <c>(a+)+</c> at <see cref="Start"/> (length <see cref="Length"/>) in the pattern, with
/// two rewrites of that span: atomic <c>(?&gt;a+)+</c>, and the simpler <c>a+</c> (null when no equivalent simple
/// form exists, e.g. <c>(ab+)+</c>).
/// </summary>
public sealed record BacktrackingHint(int Start, int Length, string Fragment, string AtomicRewrite, string? Simplified);
