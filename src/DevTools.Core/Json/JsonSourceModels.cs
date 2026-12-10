namespace DevTools.Core.Json;

/// <summary>
/// A place in a text, as editors show it: 1-based line and column. <see cref="Column"/> counts UTF-16 chars (what
/// Monaco and JavaScript count), so <c>ü</c> or a tab is 1 and an emoji is 2.
/// </summary>
// DEV NOTE: `readonly record struct` is a small value type with value equality — a Go struct you compare with ==.
// No heap allocation, so returning millions of them costs nothing (a `record class` would allocate each one).
public readonly record struct TextPosition(int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

/// <summary>The first syntax error in a text. Parsing stops there, so a text has at most one.</summary>
/// <param name="At">Where parsing failed.</param>
/// <param name="Code">Stable id of the rule, e.g. <c>expected-comma-or-brace</c>; tests and hints match on it.</param>
/// <param name="Message">Our own wording (never the raw .NET message), e.g. "Expected ',' or '}' after property value".</param>
/// <param name="Hint">A plain-language explanation when a rule recognises the mistake, else null.</param>
/// <param name="Length">How many chars on the line to underline (at least 1).</param>
public sealed record JsonSyntaxError(TextPosition At, string Code, string Message, string? Hint, int Length = 1)
{
    /// <summary>"Expected ',' or '}' after property value — line 14, column 5".</summary>
    public string Describe() => $"{Message} — line {At.Line}, column {At.Column}";
}

/// <summary>How strict <see cref="JsonSource.Parse"/> is. The defaults are RFC 8259.</summary>
/// <param name="AllowComments">Skip <c>//</c> and <c>/* */</c> comments (JSONC; used by the Minifier later).</param>
/// <param name="AllowTrailingCommas">Accept <c>[1,]</c> and <c>{"a":1,}</c>.</param>
/// <param name="MaxDepth">Deepest nesting of objects and arrays; the root container is depth 1.</param>
/// <param name="BuildTree">Record every node so <see cref="JsonSourceTree"/> can find values by path. Off, the parse only checks and counts.</param>
public sealed record JsonSourceOptions(bool AllowComments = false, bool AllowTrailingCommas = false, int MaxDepth = 256, bool BuildTree = true)
{
    public static readonly JsonSourceOptions Strict = new();
}

/// <summary>Counts gathered during a parse: the validator's stats tiles.</summary>
/// <param name="Keys">Property names at all depths.</param>
/// <param name="MaxDepth">Deepest container nesting (0 for a scalar root).</param>
/// <param name="Arrays">Number of arrays.</param>
/// <param name="ArrayItems">Items in all arrays together.</param>
/// <param name="Nodes">Values of every kind, containers included.</param>
public sealed record JsonCounts(int Keys, int MaxDepth, int Arrays, int ArrayItems, int Nodes);

/// <summary>
/// What <see cref="JsonSource.Parse"/> returns. Exactly one of <see cref="Error"/> and <see cref="Counts"/> is set,
/// unless the text is empty (only whitespace): then both are null.
/// </summary>
// DEV NOTE: a user's bad JSON is an expected outcome, not an exceptional one, so it is a value in the result —
// Go's `(result, err)` pair folded into one record. Exceptions are kept for bugs and for cancellation.
public sealed record JsonParseResult(JsonSourceTree? Tree, JsonSyntaxError? Error, TimeSpan Elapsed)
{
    public JsonCounts? Counts { get; init; }

    /// <summary>True when the text was empty or whitespace only: nothing to validate.</summary>
    public bool IsEmpty => Error is null && Counts is null;

    public bool IsValid => Error is null && Counts is not null;
}

/// <summary>What kind of JSON value a node is.</summary>
public enum JsonNodeKind : byte
{
    Object,
    Array,
    String,
    Number,
    True,
    False,
    Null,
}
