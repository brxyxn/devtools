using System.Globalization;
using DevTools.Core.Base64;

namespace DevTools.Core.Mermaid;

/// <summary>Sentences the spec fixes, kept here so xUnit can check them without rendering the page.</summary>
public static class MermaidText
{
    private static readonly CultureInfo _inv = CultureInfo.InvariantCulture;

    /// <summary>"Rendered in 38 ms".</summary>
    public static string Rendered(double ms) => $"Rendered in {Math.Max(0, (int)Math.Round(ms)).ToString("N0", _inv)} ms";

    /// <summary>"Saved 10:38", in the user's local time.</summary>
    public static string Saved(DateTime savedUtc, TimeZoneInfo zone) =>
        "Saved " + TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(savedUtc, DateTimeKind.Utc), zone).ToString("HH:mm", _inv);

    /// <summary>"Zoom 100%".</summary>
    public static string Percent(double zoom) => $"{Math.Round(zoom * 100).ToString(_inv)}%";

    /// <summary>"Copied 10 lines of Mermaid source".</summary>
    public static string CopiedSource(string source)
    {
        var lines = MermaidSource.LineCount(source);
        return $"Copied {lines.ToString("N0", _inv)} {(lines == 1 ? "line" : "lines")} of Mermaid source";
    }

    /// <summary>"Copied SVG markup (6.1 KB)".</summary>
    public static string CopiedSvg(long bytes) => $"Copied SVG markup ({ByteSize.Format(bytes)})";

    /// <summary>The Scale choice: "2x · 1040×1120".</summary>
    public static string ScaleLabel(int scale, double width, double height) =>
        $"{scale.ToString(_inv)}x · {Px(width * scale)}×{Px(height * scale)}";

    /// <summary>The toast after a one-shot export: "Saved checkout-flow@2x.png (1040 × 1120)"; SVG and PDF without size.</summary>
    public static string Exported(string fileName, ExportFormat format, int width, int height) => format == ExportFormat.Png
        ? $"Saved {fileName} ({width.ToString(_inv)} × {height.ToString(_inv)})"
        : $"Saved {fileName}";

    /// <summary>The note when a PNG would exceed the canvas limit: "Reduced to 1.6x — canvas limit".</summary>
    public static string Reduced(double scale) => $"Reduced to {Math.Floor(scale * 10) / 10:0.#}x — canvas limit".Replace(',', '.');

    /// <summary>The Markdown block picker's row: "Block 1 (flowchart, line 12)".</summary>
    public static string Block(int index, int line, string source) =>
        $"Block {(index + 1).ToString(_inv)} ({MermaidSource.KindLabel(source)}, line {line.ToString(_inv)})";

    /// <summary>The theme select's labels.</summary>
    public static string Theme(DiagramTheme theme) => theme switch
    {
        DiagramTheme.Match => "Match app",
        _ => theme.ToString(),
    };

    /// <summary>The theme as stored in the <c>Diagram</c> table and sent to the browser: "match", "forest" …</summary>
    public static string ThemeId(DiagramTheme theme) => theme.ToString().ToLowerInvariant();

    private static string Px(double value) => Math.Round(value).ToString(_inv);
}
