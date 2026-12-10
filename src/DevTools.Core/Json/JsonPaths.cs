using System.Text;

namespace DevTools.Core.Json;

/// <summary>
/// Conversions between path notations. JSON Schema libraries report places as JSON Pointers (<c>/items/2/price</c>,
/// RFC 6901); people read JSONPath (<c>$.items[2].price</c>).
/// </summary>
public static class JsonPaths
{
    /// <summary><c>/items/2/a~1b</c> → <c>["items", "2", "a/b"]</c>. The root (<c>""</c> or <c>"#"</c>) has no segments.</summary>
    public static IReadOnlyList<string> ParsePointer(string pointer)
    {
        var p = pointer.StartsWith('#') ? Uri.UnescapeDataString(pointer[1..]) : pointer;
        if (p.Length == 0)
        {
            return [];
        }

        return p.TrimStart('/').Split('/').Select(s => s.Replace("~1", "/").Replace("~0", "~")).ToList();
    }

    /// <summary>
    /// <c>["items", "2", "price"]</c> → <c>$.items[2].price</c>. The tree decides whether a number is an array index
    /// (<c>[2]</c>) or a property name that happens to be digits (<c>['2']</c>).
    /// </summary>
    public static string ToJsonPath(JsonSourceTree? tree, IReadOnlyList<string> segments)
    {
        var sb = new StringBuilder("$");
        var node = tree?.Root ?? JsonNodeRef.None;
        foreach (var segment in segments)
        {
            var isArray = !node.IsNone && tree!.Kind(node) == JsonNodeKind.Array;
            if (isArray || (node.IsNone && segment.Length > 0 && segment.All(char.IsAsciiDigit)))
            {
                sb.Append('[').Append(segment).Append(']');
            }
            else if (IsIdentifier(segment))
            {
                sb.Append('.').Append(segment);
            }
            else
            {
                sb.Append("['").Append(segment.Replace("\\", "\\\\").Replace("'", "\\'")).Append("']");
            }

            if (!node.IsNone)
            {
                node = tree!.Child(node, segment);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parses the JSONPath subset this app writes: <c>$</c>, <c>.name</c>, <c>[3]</c>, <c>['any name']</c>.
    /// Returns the segments as text (indexes too), the same shape as <see cref="ParsePointer"/>.
    /// </summary>
    public static IReadOnlyList<string> ParseJsonPath(string path)
    {
        var segments = new List<string>();
        var i = path.StartsWith('$') ? 1 : 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var start = ++i;
                while (i < path.Length && path[i] is not '.' and not '[')
                {
                    i++;
                }

                segments.Add(path[start..i]);
            }
            else if (path[i] == '[' && i + 1 < path.Length && path[i + 1] is '\'' or '"')
            {
                var quote = path[i + 1];
                var sb = new StringBuilder();
                i += 2;
                while (i < path.Length && path[i] != quote)
                {
                    if (path[i] == '\\' && i + 1 < path.Length)
                    {
                        i++;
                    }

                    sb.Append(path[i++]);
                }

                segments.Add(sb.ToString());
                i += 2; // closing quote and ]
            }
            else if (path[i] == '[')
            {
                var end = path.IndexOf(']', i);
                end = end < 0 ? path.Length : end;
                segments.Add(path[(i + 1)..end]);
                i = end + 1;
            }
            else
            {
                i++;
            }
        }

        return segments;
    }

    /// <summary>
    /// The path of a member: <c>$.a</c> + <c>b</c> → <c>$.a.b</c>; a name that is not an identifier is bracket-quoted
    /// (<c>$['first name']</c>), as <see cref="ToJsonPath"/> writes it.
    /// </summary>
    public static string Property(string parentPath, string name) => IsIdentifier(name)
        ? string.Concat(parentPath, ".", name)
        : string.Concat(parentPath, "['", name.Replace("\\", "\\\\").Replace("'", "\\'"), "']");

    /// <summary>The path of an array item: <c>$.items</c> + 2 → <c>$.items[2]</c>.</summary>
    public static string Index(string parentPath, int index) =>
        string.Concat(parentPath, "[", index.ToString(System.Globalization.CultureInfo.InvariantCulture), "]");

    private static bool IsIdentifier(string s) =>
        s.Length > 0 && (char.IsLetter(s[0]) || s[0] is '_' or '$') && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');
}
