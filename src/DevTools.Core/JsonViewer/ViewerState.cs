using System.Text.Json.Serialization;

namespace DevTools.Core.JsonViewer;

/// <summary>The saved document (tool state key <c>input</c>); not saved over 10 MB.</summary>
public sealed record ViewerInput(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("fileName")] string FileName);

/// <summary>The saved view (key <c>view</c>): <c>tree</c> or <c>raw</c>, and the path format.</summary>
public sealed record ViewerView(
    [property: JsonPropertyName("mode")] string Mode = ViewerView.Tree,
    [property: JsonPropertyName("pathFormat")] string PathFormat = "jsonpath")
{
    public const string Tree = "tree";
    public const string Raw = "raw";

    public PathStyle Style => PathFormat switch
    {
        "js" => PathStyle.JavaScript,
        "jq" => PathStyle.Jq,
        _ => PathStyle.JsonPath,
    };

    public static string Format(PathStyle style) => style switch
    {
        PathStyle.JavaScript => "js",
        PathStyle.Jq => "jq",
        _ => "jsonpath",
    };
}

/// <summary>The saved search (key <c>search</c>): query and scope <c>both</c>, <c>keys</c> or <c>values</c>.</summary>
public sealed record ViewerSearch(
    [property: JsonPropertyName("query")] string Query = "",
    [property: JsonPropertyName("scope")] string Scope = "both")
{
    public SearchScope ToScope() => Scope switch
    {
        "keys" => SearchScope.Keys,
        "values" => SearchScope.Values,
        _ => SearchScope.KeysAndValues,
    };

    public static string From(SearchScope scope) => scope switch
    {
        SearchScope.Keys => "keys",
        SearchScope.Values => "values",
        _ => "both",
    };
}

/// <summary>The saved fold and selection (key <c>treeState</c>), as JSONPaths so they survive edits and restarts.</summary>
public sealed record ViewerTreeState(
    [property: JsonPropertyName("expanded")] IReadOnlyList<string> Expanded,
    [property: JsonPropertyName("selected")] string? Selected);
