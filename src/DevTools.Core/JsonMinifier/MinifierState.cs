using System.Text.Json.Serialization;
using DevTools.Core.Json;

namespace DevTools.Core.JsonMinifier;

/// <summary>The saved input (tool state key <c>input</c>): text, the name it came with, and the JSONC flag.</summary>
// DEV NOTE: `[property: JsonPropertyName(...)]` puts the attribute on the generated property, not the constructor
// parameter — like a Go struct tag `json:"text"`. The store serialises with default (PascalCase) names otherwise.
public sealed record MinifierInput(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("stripJsonc")] bool StripJsonc = false);

/// <summary>The saved options (tool state key <c>options</c>), in the spec's wire format.</summary>
/// <param name="Mode"><c>minify</c> or <c>pretty</c>.</param>
/// <param name="Indent"><c>2</c>, <c>4</c> or <c>tab</c>.</param>
/// <param name="SortKeys">Sort object keys in the output.</param>
public sealed record MinifierOptions(
    [property: JsonPropertyName("mode")] string Mode = "minify",
    [property: JsonPropertyName("indent")] string Indent = "2",
    [property: JsonPropertyName("sortKeys")] bool SortKeys = false)
{
    /// <summary>Format options for these settings; unknown values fall back to the defaults.</summary>
    public JsonFormatOptions ToFormatOptions(bool stripJsonc) => new(
        Mode == "pretty" ? JsonLayout.Pretty : JsonLayout.Minify,
        Indent switch
        {
            "4" => IndentStyle.FourSpaces,
            "tab" => IndentStyle.Tab,
            _ => IndentStyle.TwoSpaces,
        },
        SortKeys,
        stripJsonc);

    public static MinifierOptions From(JsonFormatOptions options) => new(
        options.Layout == JsonLayout.Pretty ? "pretty" : "minify",
        options.Indent switch
        {
            IndentStyle.FourSpaces => "4",
            IndentStyle.Tab => "tab",
            _ => "2",
        },
        options.SortKeys);
}
