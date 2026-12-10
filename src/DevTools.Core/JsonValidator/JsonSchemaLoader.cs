using System.Text.Json;
using System.Text.RegularExpressions;
using DevTools.Core.Json;
using Json.Schema;

namespace DevTools.Core.JsonValidator;

/// <summary>
/// Turns the schema editor's text into a usable <see cref="JsonSchema"/> (JsonSchema.Net), or explains why it
/// cannot: a syntax error with line and column, an unsupported draft, a remote <c>$ref</c>.
/// </summary>
public static partial class JsonSchemaLoader
{
    /// <summary>The draft and the error (if any) of a schema text, for the schema panel.</summary>
    public static SchemaInfo Inspect(string schemaText) => Load(schemaText).Info;

    /// <summary>Builds the schema. <c>Schema</c> is null exactly when <c>Info.Error</c> is set.</summary>
    public static (JsonSchema? Schema, SchemaInfo Info) Load(string schemaText)
    {
        var parsed = JsonSource.Parse(schemaText, JsonSourceOptions.Strict with { BuildTree = false });
        if (parsed.IsEmpty)
        {
            return (null, new SchemaInfo(null, "Schema is not valid: the schema is empty"));
        }

        if (parsed.Error is { } syntax)
        {
            return (null, new SchemaInfo(null, $"Schema is not valid: {syntax.Describe()}"));
        }

        using var doc = JsonDocument.Parse(StripBom(schemaText), new JsonDocumentOptions { MaxDepth = 256 });
        var root = doc.RootElement;
        string? draft = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("$schema", out var dialect) && dialect.ValueKind == JsonValueKind.String)
        {
            var uri = dialect.GetString() ?? "";
            if (uri.Contains("draft-04") || uri.Contains("draft-03"))
            {
                return (null, new SchemaInfo(null, "Schema is not valid: draft-04 and older are not supported. Use draft-06 or later."));
            }

            draft = DraftName(uri);
        }
        else if (root.ValueKind is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
        {
            return (null, new SchemaInfo(null, "Schema is not valid: a schema must be an object or true/false"));
        }

        try
        {
            // A fresh registry per build: nothing is fetched (no network), and a schema's $id never clashes with
            // the one from the previous keystroke in the process-wide registry.
            var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
            var schema = JsonSchema.Build(root.Clone(), options);
            return (schema, new SchemaInfo(draft, null));
        }
        catch (Exception ex) when (ex is JsonSchemaException or RefResolutionException or ArgumentException or JsonException)
        {
            return (null, new SchemaInfo(draft, Explain(ex)));
        }
    }

    /// <summary>Message for a failure while building or evaluating a schema.</summary>
    internal static string Explain(Exception ex)
    {
        if (ex is RefResolutionException && Unresolved().Match(ex.Message) is { Success: true } m)
        {
            var uri = m.Groups[1].Value;
            var local = GeneratedBase().Replace(uri, "");
            return local != uri || uri.StartsWith('#')
                ? $"Schema is not valid: $ref '{local}' does not point to anything in this schema"
                : $"Remote $ref not supported: {uri}";
        }

        return $"Schema is not valid: {ex.Message}";
    }

    private static string? DraftName(string uri) => uri switch
    {
        _ when uri.Contains("2020-12") => "draft 2020-12",
        _ when uri.Contains("2019-09") => "draft 2019-09",
        _ when uri.Contains("draft-07") => "draft-07",
        _ when uri.Contains("draft-06") => "draft-06",
        _ => null,
    };

    internal static string StripBom(string text) => text.Length > 0 && text[0] == (char)0xFEFF ? text[1..] : text;

    [GeneratedRegex(@"Could not resolve '([^']+)'")]
    private static partial Regex Unresolved();

    // JsonSchema.Net gives a schema without $id a random base URI; hide it so a local $ref reads as "#/$defs/x".
    [GeneratedRegex(@"^https://json-everything\.lib/[0-9a-f]+")]
    private static partial Regex GeneratedBase();
}
