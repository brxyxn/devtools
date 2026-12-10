using DevTools.Core.Json;

namespace DevTools.Core.JsonValidator;

public enum ProblemSeverity
{
    /// <summary>A syntax error: the text is not JSON.</summary>
    Error,

    /// <summary>A schema violation: valid JSON with the wrong shape.</summary>
    Warning,
}

/// <summary>One row of the Problems list and one marker in the editor.</summary>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based UTF-16 column.</param>
/// <param name="Message">List text: "Expected ',' or '}' after property value" or "expected number, got string ("56.50")".</param>
/// <param name="Path">JSONPath for schema violations (<c>$.items[2].price</c>), null for syntax errors.</param>
/// <param name="Severity">Error (syntax) or Warning (schema).</param>
/// <param name="Hint">Plain-language explanation, when known.</param>
public sealed record JsonProblem(int Line, int Column, string Message, string? Path, ProblemSeverity Severity, string? Hint)
{
    /// <summary>Chars to underline on the line (at least 1).</summary>
    public int Length { get; init; } = 1;

    /// <summary>Text shown at the end of the line in the editor: "Schema: expected number, got string".</summary>
    public string Inline { get; init; } = "";

    public TextPosition At => new(Line, Column);
}

/// <summary>The stats tiles of a valid document.</summary>
/// <param name="Keys">Property names at all depths.</param>
/// <param name="MaxDepth">Deepest nesting of objects and arrays.</param>
/// <param name="SizeBytes">UTF-8 size of the text as typed.</param>
/// <param name="Arrays">Number of arrays.</param>
/// <param name="ArrayItems">Items in all arrays together.</param>
/// <param name="Lines">Line count.</param>
public sealed record JsonStats(int Keys, int MaxDepth, long SizeBytes, int Arrays, int ArrayItems, int Lines);

/// <summary>What the text looks like when it is not JSON: <c>html</c>, <c>xml</c> or <c>form</c>.</summary>
/// <param name="Kind">"html", "xml" or "form".</param>
/// <param name="Title">Callout title: "This is HTML, not JSON".</param>
/// <param name="Hint">Callout hint: "Looks like a proxy error page (502 Bad Gateway from nginx) was copied …".</param>
public sealed record SniffResult(string Kind, string Title, string Hint);

/// <summary>What the schema editor holds, as far as validation is concerned.</summary>
/// <param name="Draft">"draft 2020-12", "draft 2019-09", "draft-07", "draft-06", or null when <c>$schema</c> is missing or unknown.</param>
/// <param name="Error">"Schema is not valid: … — line L, column C", or null when the schema can be used.</param>
public sealed record SchemaInfo(string? Draft, string? Error);

/// <summary>The "Insert missing ','" quick fix: insert <see cref="Insert"/> at <see cref="At"/>.</summary>
public sealed record QuickFix(string Label, TextPosition At, string Insert);

/// <summary>Everything the page shows after one validation run.</summary>
/// <param name="IsValidJson">The text parses as RFC 8259 JSON.</param>
/// <param name="PassesSchema">True/false when a usable schema was checked; null when no schema, the schema is broken, or the JSON does not parse.</param>
/// <param name="Problems">Syntax error (at most one) or schema violations (at most <see cref="JsonValidator.MaxSchemaProblems"/>), in text order.</param>
/// <param name="Stats">Counts for a valid document.</param>
/// <param name="Sniffed">"html", "xml", "form" or null.</param>
/// <param name="Elapsed">Parse plus schema time.</param>
public sealed record JsonValidationResult(bool IsValidJson, bool? PassesSchema, IReadOnlyList<JsonProblem> Problems,
    JsonStats? Stats, string? Sniffed, TimeSpan Elapsed)
{
    public static readonly JsonValidationResult Empty = new(false, null, [], null, null, TimeSpan.Zero) { IsEmpty = true };

    /// <summary>Empty or whitespace-only input: the page shows its empty state.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>The syntax error, when there is one.</summary>
    public JsonSyntaxError? Syntax { get; init; }

    /// <summary>Title and hint when the text looks like HTML, XML or form data.</summary>
    public SniffResult? Sniff { get; init; }

    /// <summary>The schema's draft and its own error, when a schema was given.</summary>
    public SchemaInfo? Schema { get; init; }

    /// <summary>All schema violations, including those cut from <see cref="Problems"/> by the cap.</summary>
    public int SchemaViolationCount { get; init; }

    /// <summary>Parse time alone (the callout's "Parsed in 0.4 ms").</summary>
    public TimeSpan ParseElapsed { get; init; }
}
