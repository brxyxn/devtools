using System.Text.Json.Serialization;

namespace DevTools.Core.Diff;

/// <summary>The tool's fixed limits.</summary>
public static class DiffLimits
{
    /// <summary>Pause after the last keystroke before the diff is computed again.</summary>
    public const int DebounceMs = 300;

    /// <summary>Above this size per side the page warns and keeps unchanged regions collapsed.</summary>
    public const long ResponsiveBytes = 5L * 1024 * 1024;

    /// <summary>Largest file accepted per side (open, paste or drop).</summary>
    public const long MaxFileBytes = 25L * 1024 * 1024;

    /// <summary>Unchanged lines kept around a change when unchanged regions collapse.</summary>
    public const int CollapseContext = 3;
}

/// <summary>The toolbar's settings (tool state key <c>options</c>).</summary>
/// <param name="JsonMode">JSON-aware mode instead of Text.</param>
/// <param name="Inline">Inline view instead of side by side.</param>
/// <param name="IgnoreWhitespace">Ignore whitespace.</param>
/// <param name="IgnoreCase">Ignore case.</param>
/// <param name="IgnoreLineEndings">Ignore line endings (CRLF vs LF).</param>
/// <param name="IgnoreKeyOrder">JSON-aware: ignore key order.</param>
/// <param name="IgnoreArrayOrder">JSON-aware: ignore array order.</param>
/// <param name="Collapse">Collapse unchanged regions.</param>
public sealed record DiffViewOptions(
    [property: JsonPropertyName("jsonMode")] bool JsonMode = false,
    [property: JsonPropertyName("inline")] bool Inline = false,
    [property: JsonPropertyName("ignoreWhitespace")] bool IgnoreWhitespace = false,
    [property: JsonPropertyName("ignoreCase")] bool IgnoreCase = false,
    [property: JsonPropertyName("ignoreLineEndings")] bool IgnoreLineEndings = true,
    [property: JsonPropertyName("ignoreKeyOrder")] bool IgnoreKeyOrder = true,
    [property: JsonPropertyName("ignoreArrayOrder")] bool IgnoreArrayOrder = false,
    [property: JsonPropertyName("collapse")] bool Collapse = true)
{
    [JsonIgnore]
    public DiffOptions Text => new(IgnoreWhitespace, IgnoreCase, IgnoreLineEndings, DiffLimits.CollapseContext);

    [JsonIgnore]
    public JsonDiffOptions Json => new(IgnoreKeyOrder, IgnoreArrayOrder);
}
