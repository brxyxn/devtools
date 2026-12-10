using System.Globalization;
using DevTools.Core.Json;

namespace DevTools.Core.JsonViewer;

/// <summary>The inspector's type badge, type line and value for a node.</summary>
public static class JsonNodeDescriber
{
    /// <summary>Containers up to this many UTF-8 bytes are shown and copied pretty-printed.</summary>
    public const int PrettyLimitBytes = 2 * 1024;

    public static NodeDetails Describe(JsonDocumentIndex index, int id)
    {
        var node = index.Nodes[id];
        var raw = index.RawText(id);
        return node.Kind switch
        {
            JsonNodeKind.Object or JsonNodeKind.Array => Container(index, node, raw),
            JsonNodeKind.String => new NodeDetails("string", StringLine(raw), raw, raw),
            JsonNodeKind.Number => new NodeDetails("number", NumberLine(raw), raw, raw),
            JsonNodeKind.Null => new NodeDetails("null", "null", raw, raw),
            _ => new NodeDetails("bool", "bool", raw, raw),
        };
    }

    /// <summary><c>object {3}</c>, <c>array [248]</c>, <c>string</c>, <c>number</c>, <c>bool</c>, <c>null</c>.</summary>
    public static string Badge(JsonNode node) => node.Kind switch
    {
        JsonNodeKind.Object => $"object {{{node.ChildCount}}}",
        JsonNodeKind.Array => $"array [{node.ChildCount}]",
        JsonNodeKind.String => "string",
        JsonNodeKind.Number => "number",
        JsonNodeKind.Null => "null",
        _ => "bool",
    };

    private static NodeDetails Container(JsonDocumentIndex index, JsonNode node, string raw)
    {
        var isObject = node.Kind == JsonNodeKind.Object;
        var count = ViewerText.Plural(node.ChildCount, isObject ? "key" : "item", isObject ? "keys" : "items");
        var typeLine = $"{(isObject ? "object" : "array")} · {count}";
        if (index.RawBytes(node.Id) <= PrettyLimitBytes)
        {
            // The v1.2.0 preserving formatter: only whitespace moves, so 89.0 and "\n" come out as written.
            var pretty = JsonFormatter.Format(raw, JsonIndent.TwoSpaces);
            return new NodeDetails(Badge(node), typeLine, pretty, pretty);
        }

        var summary = isObject ? $"{{ … {count} }}" : $"[ … {count} ]";
        return new NodeDetails(Badge(node), typeLine, summary, raw);
    }

    /// <summary>
    /// <c>string · 20 chars · 22 B</c>, plus <c>· contains \n</c> for up to two distinct escapes. Chars are decoded
    /// text elements (an emoji is one); bytes are the raw token's UTF-8 size, quotes included.
    /// </summary>
    public static string StringLine(string raw)
    {
        var decoded = JsonStrings.Decode(raw.AsSpan(1, raw.Length - 2));
        // DEV NOTE: a "text element" is what a reader sees as one character (a grapheme cluster): 👍🏽 is 4 UTF-16
        // chars but 1 element. Go needs a library for this (rivo/uniseg); JS has Intl.Segmenter.
        var chars = new StringInfo(decoded).LengthInTextElements;
        var line = $"string · {ViewerText.Plural(chars, "char", "chars")} · {System.Text.Encoding.UTF8.GetByteCount(raw)} B";
        var escapes = Escapes(raw);
        return escapes.Count == 0 ? line : $"{line} · contains {string.Join(", ", escapes)}";
    }

    // The first two distinct escapes in a string token, as written: \n, \", é …
    private static List<string> Escapes(string raw)
    {
        var found = new List<string>();
        var kinds = new HashSet<char>();
        for (var i = 1; i < raw.Length - 1 && found.Count < 2; i++)
        {
            if (raw[i] != '\\')
            {
                continue;
            }

            var e = raw[i + 1];
            if (kinds.Add(e))
            {
                found.Add(e == 'u' && i + 6 <= raw.Length ? raw.Substring(i, 6) : raw.Substring(i, 2));
            }

            i += e == 'u' ? 5 : 1;
        }

        return found;
    }

    /// <summary><c>number · integer</c>, <c>number · decimal</c>, or <c>number · decimal (kept as 89.0)</c> when the source is not the shortest form.</summary>
    public static string NumberLine(string raw)
    {
        var isInteger = raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0;
        if (isInteger)
        {
            return raw == "-0" ? "number · integer (kept as -0)" : "number · integer";
        }

        // DEV NOTE: double.ToString("R") is the shortest text that parses back to the same double — what JS's
        // String(89.0) prints ("89") and Go's strconv.FormatFloat(f, 'g', -1, 64) gives.
        var value = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        return shortest == raw ? "number · decimal" : $"number · decimal (kept as {raw})";
    }
}
