using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DevTools.Core.RegexChecker;

/// <summary>The tool's fixed limits and choices.</summary>
public static class RegexLimits
{
    /// <summary>Largest test text accepted (typed, pasted, opened or dropped).</summary>
    public const long MaxTextBytes = 5L * 1024 * 1024;

    /// <summary>Largest test text kept for the next session; larger text is not stored.</summary>
    public const int MaxSavedTextChars = 1024 * 1024;

    /// <summary>The Timeout select's choices, in milliseconds.</summary>
    public static readonly IReadOnlyList<int> TimeoutChoicesMs = [100, 250, 1000, 5000];

    public const int DefaultTimeoutMs = 250;

    /// <summary>The flags the chips toggle; anything else (Compiled, CultureInvariant, ECMAScript) is never set.</summary>
    public const RegexOptions AllowedOptions = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline |
        RegexOptions.ExplicitCapture | RegexOptions.IgnorePatternWhitespace | RegexOptions.RightToLeft | RegexOptions.NonBacktracking;
}

/// <summary>The saved pattern and settings (tool state key <c>state</c>), in the spec's wire format.</summary>
/// <param name="Pattern">The pattern as typed.</param>
/// <param name="Options"><see cref="RegexOptions"/> as an int.</param>
/// <param name="TimeoutMs">One of <see cref="RegexLimits.TimeoutChoicesMs"/>.</param>
/// <param name="Replacement">The replace preview's input.</param>
/// <param name="ReplaceVisible">The replace panel is shown.</param>
/// <param name="SelectedMatch">0-based index of the selected match.</param>
public sealed record RegexSavedState(
    [property: JsonPropertyName("pattern")] string Pattern = "",
    [property: JsonPropertyName("options")] int Options = 0,
    [property: JsonPropertyName("timeoutMs")] int TimeoutMs = RegexLimits.DefaultTimeoutMs,
    [property: JsonPropertyName("replacement")] string Replacement = "",
    [property: JsonPropertyName("replaceVisible")] bool ReplaceVisible = true,
    [property: JsonPropertyName("selectedMatch")] int SelectedMatch = 0)
{
    // Values from an older or hand-edited database fall back to safe ones.
    [JsonIgnore]
    public RegexOptions OptionsValue => (RegexOptions)Options & RegexLimits.AllowedOptions;

    [JsonIgnore]
    public int TimeoutValue => RegexLimits.TimeoutChoicesMs.Contains(TimeoutMs) ? TimeoutMs : RegexLimits.DefaultTimeoutMs;
}

/// <summary>
/// The saved test text (tool state key <c>text</c>). Text over 1 MB is not stored: <see cref="Text"/> is empty and
/// <see cref="SkippedChars"/> says how long it was, for the "too large to keep" status.
/// </summary>
/// <param name="Text">The test text, or empty when it was too large.</param>
/// <param name="SkippedChars">Length of a text too large to keep, else 0.</param>
/// <param name="SourceName">File name or provenance shown in the editor head ("git log --oneline").</param>
public sealed record RegexSavedText(
    [property: JsonPropertyName("text")] string Text = "",
    [property: JsonPropertyName("sourceName")] string? SourceName = null,
    [property: JsonPropertyName("skippedChars")] long SkippedChars = 0);
