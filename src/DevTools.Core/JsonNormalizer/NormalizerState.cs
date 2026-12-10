using System.Text.Json.Serialization;

namespace DevTools.Core.JsonNormalizer;

/// <summary>The saved input (tool state key <c>input</c>): text and the name it came with.</summary>
public sealed record NormalizerInput(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("fileName")] string FileName);

/// <summary>The saved options (tool state key <c>options</c>), in the spec's wire format.</summary>
/// <param name="Case"><c>snake</c>, <c>camel</c> or <c>pascal</c>.</param>
/// <param name="Recursive">Rename nested keys too.</param>
/// <param name="Acronyms"><c>words</c> or <c>preserve</c>.</param>
/// <param name="SortKeys">Sort keys in the output.</param>
/// <param name="Collisions"><c>keepFirst</c>, <c>keepSecond</c>, <c>leaveUnrenamed</c> or <c>fail</c>.</param>
public sealed record NormalizerOptions(
    [property: JsonPropertyName("case")] string Case = "snake",
    [property: JsonPropertyName("recursive")] bool Recursive = true,
    [property: JsonPropertyName("acronyms")] string Acronyms = "words",
    [property: JsonPropertyName("sortKeys")] bool SortKeys = false,
    [property: JsonPropertyName("collisions")] string Collisions = "keepFirst")
{
    /// <summary>Normalize options for these settings; unknown values fall back to the defaults.</summary>
    public NormalizeOptions ToNormalizeOptions() => new(
        Case switch
        {
            "pascal" => KeyCase.Pascal,
            "camel" => KeyCase.Camel,
            _ => KeyCase.Snake,
        },
        Recursive,
        Acronyms == "preserve" ? AcronymStyle.Preserve : AcronymStyle.AsWords,
        SortKeys,
        Collisions switch
        {
            "keepSecond" => CollisionRule.KeepSecond,
            "leaveUnrenamed" => CollisionRule.LeaveUnrenamed,
            "fail" => CollisionRule.Fail,
            _ => CollisionRule.KeepFirst,
        });

    public static NormalizerOptions From(NormalizeOptions options) => new(
        options.Case switch
        {
            KeyCase.Pascal => "pascal",
            KeyCase.Camel => "camel",
            _ => "snake",
        },
        options.Recursive,
        options.Acronyms == AcronymStyle.Preserve ? "preserve" : "words",
        options.SortKeys,
        options.Collisions switch
        {
            CollisionRule.KeepSecond => "keepSecond",
            CollisionRule.LeaveUnrenamed => "leaveUnrenamed",
            CollisionRule.Fail => "fail",
            _ => "keepFirst",
        });
}
