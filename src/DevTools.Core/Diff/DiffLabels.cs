using System.Globalization;
using DevTools.Core.Json;

namespace DevTools.Core.Diff;

/// <summary>Every sentence the spec fixes, kept here so xUnit can check them without rendering the page.</summary>
public static class DiffLabels
{
    private static readonly CultureInfo _inv = CultureInfo.InvariantCulture;

    /// <summary>"Change 2 of 3", "No changes", or "1 change" when nothing is selected yet.</summary>
    public static string Position(int current, int count) => count switch
    {
        0 => "No changes",
        _ when current < 0 => count == 1 ? "1 change" : $"{count.ToString("N0", _inv)} changes",
        _ => $"Change {(current + 1).ToString("N0", _inv)} of {count.ToString("N0", _inv)}",
    };

    /// <summary>"36 lines · LF".</summary>
    public static string SideInfo(DiffText text) =>
        $"{text.DisplayCount.ToString("N0", _inv)} {(text.DisplayCount == 1 ? "line" : "lines")} · {text.LineEnding}";

    /// <summary>"Diff in 4 ms".</summary>
    public static string Elapsed(TimeSpan elapsed) => $"Diff in {Math.Max(0, (int)Math.Round(elapsed.TotalMilliseconds)).ToString("N0", _inv)} ms";

    /// <summary>The Semantic changes panel subtitle.</summary>
    public static string JsonSubtitle(JsonDiffOptions o, int reordered) => o.IgnoreKeyOrder
        ? $"parsed values · formatting and key order ignored ({reordered.ToString("N0", _inv)} reordered {(reordered == 1 ? "key" : "keys")} hidden)"
        : "parsed values · formatting ignored";

    /// <summary>"Right side isn't valid JSON — line 9, column 52".</summary>
    public static string InvalidTitle(DiffSide side, JsonSyntaxError error) =>
        error.Code == "empty"
            ? $"{Side(side)} side is empty"
            : $"{Side(side)} side isn’t valid JSON — line {error.At.Line}, column {error.At.Column}";

    /// <summary>"Unterminated string. JSON-aware mode is paused; showing a plain text diff until it parses."</summary>
    public static string InvalidDetail(JsonSyntaxError error) =>
        $"{error.Message.TrimEnd('.')}. JSON-aware mode is paused; showing a plain text diff until it parses.";

    /// <summary>Status bar: "Right side: JSON parse error 9:52".</summary>
    public static string InvalidStatus(DiffSide side, JsonSyntaxError error) =>
        error.Code == "empty" ? $"{Side(side)} side is empty" : $"{Side(side)} side: JSON parse error {error.At.Line}:{error.At.Column}";

    public static string Side(DiffSide side) => side == DiffSide.Left ? "Left" : "Right";

    /// <summary>The sign in front of a semantic change: ~ − + ↕.</summary>
    public static string Sign(JsonChangeKind kind) => kind switch
    {
        JsonChangeKind.Modified => "~",
        JsonChangeKind.Removed => "−",
        JsonChangeKind.Added => "+",
        _ => "↕",
    };

    /// <summary>Status bar when a side is too large to keep: "Not saved: the left side is over 10 MB".</summary>
    public static string NotSaved(bool left, bool right) => (left, right) switch
    {
        (true, true) => "Not saved: both sides are over 10 MB",
        (true, false) => "Not saved: the left side is over 10 MB",
        _ => "Not saved: the right side is over 10 MB",
    };

    /// <summary>Toast after Copy as patch: "Copied unified patch (38 lines)".</summary>
    public static string PatchCopied(string patch)
    {
        var lines = patch.Count(c => c == '\n');
        return $"Copied unified patch ({lines.ToString("N0", _inv)} {(lines == 1 ? "line" : "lines")})";
    }
}
