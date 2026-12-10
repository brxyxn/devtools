using System.Globalization;
using DevTools.Core.Json;

namespace DevTools.Core.JsonMinifier;

/// <summary>How a size change reads: smaller (green), the same (neutral) or larger (amber).</summary>
public enum SizeChange
{
    Smaller,
    Same,
    Larger,
}

/// <summary>The Minifier's wording and number formats, kept here so they are tested without a browser.</summary>
public static class MinifierText
{
    /// <summary>"812 B", "12.4 KB", "52.3 MB" (1 KB = 1024 B, one decimal).</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>The change rounded to one decimal, as the badge colours it.</summary>
    public static SizeChange Classify(double percent) => Math.Round(percent, 1) switch
    {
        < 0 => SizeChange.Smaller,
        > 0 => SizeChange.Larger,
        _ => SizeChange.Same,
    };

    /// <summary>"−42.7%" (Unicode minus), "±0.0%", "+3.1%".</summary>
    public static string FormatChange(double percent)
    {
        var rounded = Math.Round(percent, 1);
        var digits = Math.Abs(rounded).ToString("0.0", CultureInfo.InvariantCulture);
        return Classify(percent) switch
        {
            SizeChange.Smaller => $"−{digits}%",
            SizeChange.Larger => $"+{digits}%",
            _ => "±0.0%",
        };
    }

    /// <summary>"418 lines → 1 line".</summary>
    public static string Lines(SizeStats sizes) => $"{Plural(sizes.InputLines, "line")} → {Plural(sizes.OutputLines, "line")}";

    /// <summary>The output bar's width: output size as a percentage of the input, capped at 100.</summary>
    public static double OutputBarPercent(SizeStats sizes) =>
        sizes.InputBytes == 0 ? 100 : Math.Min(100, sizes.OutputBytes * 100.0 / sizes.InputBytes);

    /// <summary>"minified" or "pretty-printed", for toasts.</summary>
    public static string Verb(JsonLayout layout) => layout == JsonLayout.Minify ? "minified" : "pretty-printed";

    /// <summary>"2 spaces", "4 spaces" or "tabs".</summary>
    public static string IndentLabel(IndentStyle indent) => indent switch
    {
        IndentStyle.FourSpaces => "4 spaces",
        IndentStyle.Tab => "tabs",
        _ => "2 spaces",
    };

    /// <summary>The status bar's options: "Minify", "Pretty-print · 2 spaces", "Pretty-print · tabs".</summary>
    public static string OptionsLabel(JsonFormatOptions options) =>
        options.Layout == JsonLayout.Minify ? "Minify" : $"Pretty-print · {IndentLabel(options.Indent)}";

    /// <summary>The output editor's foot: "soft wrap · 1 line", "2 spaces · 418 lines", "tabs · 418 lines".</summary>
    public static string OutputFoot(JsonLayout layout, IndentStyle indent, int lines) =>
        $"{(layout == JsonLayout.Minify ? "soft wrap" : IndentLabel(indent))} · {Plural(lines, "line")}";

    /// <summary>
    /// The error callout's title: "Invalid JSON — unexpected character '/' at line 3, column 5". The shared parser's
    /// message is used, starting lower case; a comment is named by its first char, as the mockup shows.
    /// </summary>
    public static string ErrorTitle(JsonSyntaxError error)
    {
        var what = error.Code == "comment" ? "unexpected character '/'" : char.ToLowerInvariant(error.Message[0]) + error.Message[1..];
        return $"Invalid JSON — {what} at line {error.At.Line}, column {error.At.Column}";
    }

    /// <summary>The message drawn at the end of the error line: "Unexpected '/' — line 3, column 5".</summary>
    public static string ErrorInline(JsonSyntaxError error) =>
        error.Code == "comment" ? $"Unexpected '/' — line {error.At.Line}, column {error.At.Column}" : error.Describe();

    /// <summary>
    /// "Comments aren’t allowed in JSON. This looks like JSONC (e.g. appsettings or tsconfig): 2 comments and 1
    /// trailing comma found."
    /// </summary>
    public static string JsoncExplanation(JsoncReport report)
    {
        var rule = report.Comments > 0 ? "Comments aren’t allowed in JSON." : "Trailing commas aren’t allowed in JSON.";
        return $"{rule} This looks like JSONC (e.g. appsettings or tsconfig): {report.Describe()} found.";
    }

    /// <summary>"Strip comments and minify" / "Strip comments and pretty-print".</summary>
    public static string StripButton(JsonLayout layout) =>
        layout == JsonLayout.Minify ? "Strip comments and minify" : "Strip comments and pretty-print";

    /// <summary>"Removed 2 comments and 1 trailing comma — minified".</summary>
    public static string StrippedToast(JsoncReport report, JsonLayout layout) => $"Removed {report.Describe()} — {Verb(layout)}";

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} {word}s";
}
