using System.Text.Json.Serialization;

namespace DevTools.Core.Uuid;

/// <summary>The tool's fixed limits.</summary>
public static class UuidLimits
{
    /// <summary>Largest .txt / .csv validated by dropping it.</summary>
    public const long MaxDropBytes = 5L * 1024 * 1024;

    /// <summary>Longest decode input kept for the next session (a UUID in any wrap is far shorter).</summary>
    public const int MaxDecodeInputChars = 1024;
}

/// <summary>The saved options (tool state key <c>options</c>), in the spec's wire format.</summary>
/// <param name="Version"><c>v4</c> or <c>v7</c>.</param>
/// <param name="Count">1–10,000.</param>
/// <param name="Upper">UPPERCASE.</param>
/// <param name="Hyphens">8-4-4-4-12 with hyphens.</param>
/// <param name="Wrap"><c>none</c>, <c>braces</c>, <c>quoted</c> or <c>guid-parse</c>.</param>
/// <param name="Separator"><c>newline</c>, <c>comma</c>, <c>comma-quoted</c> or <c>json-array</c>.</param>
public sealed record UuidOptions(
    [property: JsonPropertyName("version")] string Version = "v7",
    [property: JsonPropertyName("count")] int Count = UuidOptions.DefaultCount,
    [property: JsonPropertyName("upper")] bool Upper = false,
    [property: JsonPropertyName("hyphens")] bool Hyphens = true,
    [property: JsonPropertyName("wrap")] string Wrap = "none",
    [property: JsonPropertyName("separator")] string Separator = "newline")
{
    public const int DefaultCount = 25;

    // Unknown values (an older or hand-edited database) fall back to the defaults.
    [JsonIgnore]
    public UuidVersion VersionValue => Version == "v4" ? UuidVersion.V4 : UuidVersion.V7;

    [JsonIgnore]
    public int CountValue => Count is >= UuidGenerator.MinCount and <= UuidGenerator.MaxCount ? Count : DefaultCount;

    [JsonIgnore]
    public UuidFormat FormatValue => new(Upper, Hyphens, Wrap switch
    {
        "braces" => UuidWrap.Braces,
        "quoted" => UuidWrap.Quoted,
        "guid-parse" => UuidWrap.GuidParse,
        _ => UuidWrap.None,
    });

    [JsonIgnore]
    public CopySeparator SeparatorValue => Separator switch
    {
        "comma" => CopySeparator.Comma,
        "comma-quoted" => CopySeparator.CommaQuoted,
        "json-array" => CopySeparator.JsonArray,
        _ => CopySeparator.NewLine,
    };

    public static UuidOptions From(UuidVersion version, int count, UuidFormat format, CopySeparator separator) => new(
        UuidText.Name(version),
        count,
        format.Upper,
        format.Hyphens,
        format.Wrap switch
        {
            UuidWrap.Braces => "braces",
            UuidWrap.Quoted => "quoted",
            UuidWrap.GuidParse => "guid-parse",
            _ => "none",
        },
        separator switch
        {
            CopySeparator.Comma => "comma",
            CopySeparator.CommaQuoted => "comma-quoted",
            CopySeparator.JsonArray => "json-array",
            _ => "newline",
        });
}
