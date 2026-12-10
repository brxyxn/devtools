using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevTools.Core.Json;
using Json.Schema;

namespace DevTools.Core.JsonValidator;

/// <summary>
/// The JSON Validator's logic: syntax check with line and column, content sniffing, stats, optional JSON Schema
/// check, the "Copy problems" text and the missing-comma quick fix. Pure functions; the page calls them off the
/// render thread.
/// </summary>
public static partial class JsonValidator
{
    /// <summary>Schema violations listed (and marked) at most; the rest are counted ("… and N more").</summary>
    public const int MaxSchemaProblems = 500;

    /// <summary>
    /// Validates <paramref name="text"/> and, when it parses and <paramref name="schema"/> is not null, checks it
    /// against that schema. User mistakes (bad JSON, bad schema) are values in the result, never exceptions.
    /// </summary>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled (a newer run started).</exception>
    public static JsonValidationResult Validate(string text, string? schema, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var parse = JsonSource.Parse(text, JsonSourceOptions.Strict with { BuildTree = schema is not null }, ct);
        var parseElapsed = parse.Elapsed;
        if (parse.IsEmpty)
        {
            return JsonValidationResult.Empty;
        }

        var schemaInfo = schema is null ? null : JsonSchemaLoader.Inspect(schema);
        if (parse.Error is { } error)
        {
            var problem = new JsonProblem(error.At.Line, error.At.Column, error.Message, null, ProblemSeverity.Error, error.Hint)
            {
                Length = error.Length,
                Inline = error.Describe(),
            };
            var sniff = ContentSniffer.Sniff(text);
            return new JsonValidationResult(false, null, [problem], null, sniff?.Kind, watch.Elapsed)
            {
                Syntax = error,
                Sniff = sniff,
                Schema = schemaInfo,
                ParseElapsed = parseElapsed,
            };
        }

        var counts = parse.Counts!;
        var stats = new JsonStats(counts.Keys, counts.MaxDepth, Encoding.UTF8.GetByteCount(text), counts.Arrays, counts.ArrayItems, TextLines.Count(text));
        var result = new JsonValidationResult(true, null, [], stats, null, TimeSpan.Zero) { Schema = schemaInfo, ParseElapsed = parseElapsed };
        if (schema is null)
        {
            return result with { Elapsed = watch.Elapsed };
        }

        ct.ThrowIfCancellationRequested();
        var (compiled, info) = JsonSchemaLoader.Load(schema);
        if (compiled is null)
        {
            return result with { Schema = info, Elapsed = watch.Elapsed };
        }

        try
        {
            var violations = CheckSchema(compiled, text, parse.Tree!, ct);
            var listed = violations.OrderBy(p => p.Line).ThenBy(p => p.Column).Take(MaxSchemaProblems).ToList();
            return result with
            {
                PassesSchema = violations.Count == 0,
                Problems = listed,
                SchemaViolationCount = violations.Count,
                Schema = info,
                Elapsed = watch.Elapsed,
            };
        }
        catch (Exception ex) when (ex is JsonSchemaException or RefResolutionException or ArgumentException)
        {
            return result with { Schema = info with { Error = JsonSchemaLoader.Explain(ex) }, Elapsed = watch.Elapsed };
        }
    }

    /// <summary>
    /// "Copy problems" text: one line per problem, <c>file:line:col message</c>; schema rows put the JSONPath
    /// before the message.
    /// </summary>
    public static string FormatProblems(IEnumerable<JsonProblem> problems, string fileName) =>
        string.Join("\n", problems.Select(p => p.Path is null
            ? $"{fileName}:{p.Line}:{p.Column} {p.Message}"
            : $"{fileName}:{p.Line}:{p.Column} {p.Path} {p.Message}"));

    /// <summary>
    /// The only quick fix: when a comma is missing between two values, insert one right after the first value
    /// (where the user would type it). Null for every other error.
    /// </summary>
    public static QuickFix? SuggestFix(string text, JsonSyntaxError error)
    {
        if (error.Code is not ("expected-comma-or-brace" or "expected-comma-or-bracket") || error.Hint is null)
        {
            return null;
        }

        // Walk back over whitespace from the error to the end of the previous value.
        var i = TextLines.OffsetOf(text, error.At);
        while (i > 0 && text[i - 1] is ' ' or '\t' or '\n' or '\r')
        {
            i--;
        }

        return new QuickFix("Insert missing ','", TextLines.PositionAt(text, i), ",");
    }

    // ---------- schema ----------

    private static List<JsonProblem> CheckSchema(JsonSchema schema, string text, JsonSourceTree tree, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(JsonSchemaLoader.StripBom(text), new JsonDocumentOptions { MaxDepth = 256 });
        ct.ThrowIfCancellationRequested();
        var results = schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        ct.ThrowIfCancellationRequested();

        var problems = new List<JsonProblem>();
        if (results.IsValid)
        {
            return problems;
        }

        foreach (var detail in results.Details ?? [])
        {
            if (detail.Errors is null || detail.IsValid)
            {
                continue;
            }

            var instance = JsonPaths.ParsePointer(detail.InstanceLocation.ToString());
            var evaluationPath = detail.EvaluationPath.ToString();
            foreach (var (keyword, message) in detail.Errors)
            {
                problems.AddRange(Describe(keyword, message, evaluationPath, instance, doc.RootElement, tree));
            }
        }

        return problems;
    }

    // Keywords that only summarise their subschemas' failures ("Some items do not match …"); the subschemas
    // report the real problem themselves.
    private static readonly HashSet<string> _applicators =
    [
        "properties", "patternProperties", "items", "prefixItems", "additionalItems", "allOf", "$ref", "$dynamicRef",
        "dependentSchemas", "unevaluatedItems", "if", "then", "else", "",
    ];

    private static IEnumerable<JsonProblem> Describe(string keyword, string message, string evaluationPath,
        IReadOnlyList<string> instance, JsonElement root, JsonSourceTree tree)
    {
        if (keyword == "required" && NameList().Match(message) is { Success: true } required)
        {
            foreach (var name in Names(required.Groups[1].Value))
            {
                yield return Problem(tree, instance, $"missing required property \"{name}\"", $"Schema: missing required \"{name}\"", whole: false);
            }

            yield break;
        }

        if (keyword is "additionalProperties" or "unevaluatedProperties" && NameList().Match(message) is { Success: true } extra)
        {
            foreach (var name in Names(extra.Groups[1].Value))
            {
                yield return Problem(tree, instance, $"property \"{name}\" is not allowed", $"Schema: \"{name}\" is not allowed", whole: false);
            }

            yield break;
        }

        // The false schema under additionalProperties repeats the summary above.
        if (_applicators.Contains(keyword) || evaluationPath.EndsWith("/additionalProperties", StringComparison.Ordinal))
        {
            yield break;
        }

        if (keyword == "type" && TypeMismatch().Match(message) is { Success: true } type)
        {
            var actual = type.Groups[1].Value;
            var expected = type.Groups[2].Value.Trim('[', ']').Replace("\"", "").Replace(",", " or ");
            var preview = Preview(Element(root, instance));
            yield return Problem(tree, instance, $"expected {expected}, got {actual}{preview}", $"Schema: expected {expected}, got {actual}", whole: true);
            yield break;
        }

        var text = message.Length > 0 ? char.ToLowerInvariant(message[0]) + message[1..] : keyword;
        yield return Problem(tree, instance, text, $"Schema: {text}", whole: true);
    }

    private static JsonProblem Problem(JsonSourceTree tree, IReadOnlyList<string> instance, string message, string inline, bool whole)
    {
        var (node, _) = tree.Find(instance);
        var at = tree.PositionOf(node);
        var (_, length) = tree.Span(node);
        var kind = tree.Kind(node);
        // Underline a scalar whole when it sits on one line; for objects and arrays only the opening bracket.
        var underline = !whole || kind is JsonNodeKind.Object or JsonNodeKind.Array || tree.PositionAt(tree.Span(node).Start + length).Line != at.Line
            ? 1
            : length;
        return new JsonProblem(at.Line, at.Column, message, JsonPaths.ToJsonPath(tree, instance), ProblemSeverity.Warning, null)
        {
            Length = underline,
            Inline = inline,
        };
    }

    private static JsonElement? Element(JsonElement root, IReadOnlyList<string> path)
    {
        var e = root;
        foreach (var segment in path)
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(segment, out var child))
            {
                e = child;
            }
            else if (e.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < e.GetArrayLength())
            {
                e = e[i];
            }
            else
            {
                return null;
            }
        }

        return e;
    }

    // ` ("56.50")` for short scalars; nothing for containers or long values.
    private static string Preview(JsonElement? e)
    {
        if (e is not { } v || v.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            return "";
        }

        var raw = v.GetRawText();
        return raw.Length <= 32 ? $" ({raw})" : "";
    }

    private static IEnumerable<string> Names(string list) =>
        list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => n.Trim('"'));

    // JsonSchema.Net 9 wording; if a later version changes it, the raw library message is shown instead.
    [GeneratedRegex(@"\[(.*)\]")]
    private static partial Regex NameList();

    [GeneratedRegex(@"^Value is ""(\w+)"" but should be (.+)$")]
    private static partial Regex TypeMismatch();
}
