using DevTools.Core.Json;

namespace DevTools.Core.JsonViewer;

/// <summary>What a search looks at: decoded keys, values (decoded strings, number and literal source text), or both.</summary>
public enum SearchScope
{
    KeysAndValues,
    Keys,
    Values,
}

/// <summary>How a node's path is written in the inspector.</summary>
public enum PathStyle
{
    /// <summary><c>$.orders[0].customer.email</c>, <c>$['first name']</c>.</summary>
    JsonPath,

    /// <summary><c>data.orders[0].customer.email</c>, <c>data["first name"]</c>.</summary>
    JavaScript,

    /// <summary><c>.orders[0].customer.email</c>, <c>.["first name"]</c>, root <c>.</c>.</summary>
    Jq,
}

/// <summary>
/// One value in the document: where it is and how it hangs in the tree, but none of its text. The text stays in
/// the source string and is sliced out with <see cref="JsonDocumentIndex.RawText"/> or <see cref="JsonDocumentIndex.KeyOf"/>
/// only for the rows on screen.
/// </summary>
/// <param name="Id">Position in <see cref="JsonDocumentIndex.Nodes"/>; nodes are numbered in text order (pre-order), the root is 0.</param>
/// <param name="Parent">Id of the containing object or array; -1 for the root.</param>
/// <param name="Depth">0 for the root, 1 for its children, …</param>
/// <param name="Kind">Object, array, string, number, true, false or null (the shared parser's kinds).</param>
/// <param name="ChildCount">Members or items; 0 for scalars and empty containers.</param>
/// <param name="KeyStart">Offset of the key's opening quote for object members, else -1.</param>
/// <param name="KeyLength">Length of the key token including its quotes; 0 when there is no key.</param>
/// <param name="Index">Position among the parent's children (the array index for items); -1 for the root.</param>
/// <param name="RawStart">Offset of the value's first char in the source (UTF-16).</param>
/// <param name="RawLength">Length of the value's source text in chars (strings include their quotes).</param>
/// <param name="At">Line and column where the value starts.</param>
// DEV NOTE: the spec named a separate JsonKind enum; the shared parser's JsonNodeKind has the same seven members,
// so the viewer reuses it instead of keeping two enums in step.
public readonly record struct JsonNode(
    int Id,
    int Parent,
    int Depth,
    JsonNodeKind Kind,
    int ChildCount,
    int KeyStart,
    int KeyLength,
    int Index,
    int RawStart,
    int RawLength,
    TextPosition At)
{
    public bool IsContainer => Kind is JsonNodeKind.Object or JsonNodeKind.Array;

    public bool HasKey => KeyStart >= 0;
}

/// <summary>A <c>{</c> or <c>[</c> that the text never closed, and where it was opened.</summary>
public sealed record OpenBracket(char Bracket, TextPosition At);

/// <summary>
/// What <see cref="JsonDocumentIndex.Build"/> returns. A valid document sets <see cref="Index"/>; invalid text sets
/// <see cref="Error"/>, plus the still-open brackets when the text simply stops (a truncated download). Empty text
/// (whitespace only) sets neither.
/// </summary>
/// <param name="Index">The indexed document, when the text is valid JSON.</param>
/// <param name="Error">The first syntax error (the shared parser's, as in the Validator).</param>
/// <param name="Unclosed">Brackets still open at the end of the text, outermost first. Empty unless the error is "unexpected end of input".</param>
/// <param name="LooksTruncated">The text ends while brackets are still open.</param>
/// <param name="Elapsed">Parse and index time.</param>
public sealed record JsonTreeBuildResult(
    JsonDocumentIndex? Index,
    JsonSyntaxError? Error,
    IReadOnlyList<OpenBracket> Unclosed,
    bool LooksTruncated,
    TimeSpan Elapsed)
{
    public bool IsEmpty => Index is null && Error is null;
}

/// <summary>The nodes a search matched, in text order, and how many matches sit under each container.</summary>
/// <param name="MatchIds">Matching node ids, ascending (= top to bottom in the text). A node counts once even if key and value both match.</param>
/// <param name="MatchesUnder">Container id → number of matches among its descendants (the "3 matches" badge on a collapsed row).</param>
/// <param name="Elapsed">Time of the scan.</param>
public sealed record SearchResult(IReadOnlyList<int> MatchIds, IReadOnlyDictionary<int, int> MatchesUnder, TimeSpan Elapsed)
{
    public static readonly SearchResult None = new([], new Dictionary<int, int>(), TimeSpan.Zero);
}

/// <summary>What the inspector shows for a node.</summary>
/// <param name="TypeBadge"><c>object {3}</c>, <c>array [248]</c>, <c>string</c>, <c>number</c>, <c>bool</c>, <c>null</c>.</param>
/// <param name="TypeLine"><c>string · 20 chars · 22 B</c>, <c>number · decimal (kept as 89.0)</c>, <c>object · 4 keys</c>.</param>
/// <param name="ValuePreview">Source text of a scalar; a pretty-printed small container; <c>{ … 9 keys }</c> for a large one.</param>
/// <param name="CopyValue">What Copy value puts on the clipboard: the full source text (small containers pretty-printed).</param>
public sealed record NodeDetails(string TypeBadge, string TypeLine, string ValuePreview, string CopyValue);
