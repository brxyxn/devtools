using System.Globalization;
using System.Text;
using DevTools.Core.Json;

namespace DevTools.Core.JsonViewer;

/// <summary>Writes a node's path as JSONPath, JavaScript or jq (generated only; nothing here evaluates a path).</summary>
public static class JsonPathFormatter
{
    /// <summary>
    /// JSONPath <c>$.orders[0].customer.email</c> / <c>$['first name']</c>; JS <c>data.orders[0]</c> /
    /// <c>data["first name"]</c>; jq <c>.orders[0]</c> / <c>.["first name"]</c>, root <c>.</c>.
    /// </summary>
    public static string Format(JsonDocumentIndex index, int id, PathStyle style)
    {
        // Root first, then each step down to the node; the root itself adds nothing after "$" / "data" / ".".
        IEnumerable<int> chain = id == 0 ? [] : index.Ancestors(id).Skip(1).Append(id);
        var sb = new StringBuilder(style switch
        {
            PathStyle.JavaScript => "data",
            PathStyle.Jq => "",
            _ => "$",
        });

        foreach (var n in chain)
        {
            var node = index.Nodes[n];
            if (index.Nodes[node.Parent].Kind == JsonNodeKind.Array)
            {
                // jq needs a dot before a bracket at the start: .[0], but .orders[0] after a name.
                if (style == PathStyle.Jq && sb.Length == 0)
                {
                    sb.Append('.');
                }

                sb.Append('[').Append(node.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
                continue;
            }

            var key = index.KeyOf(n);
            switch (style)
            {
                case PathStyle.JsonPath:
                    // The shared helper (v1.1.0) decides .name versus ['any name'], so paths match the Validator's.
                    var parent = sb.ToString();
                    sb.Clear().Append(JsonPaths.Property(parent, key));
                    break;
                case PathStyle.JavaScript:
                    if (IsJsIdentifier(key))
                    {
                        sb.Append('.').Append(key);
                    }
                    else
                    {
                        sb.Append('[').Append(Quote(key)).Append(']');
                    }

                    break;
                default:
                    if (IsJqIdentifier(key))
                    {
                        sb.Append('.').Append(key);
                    }
                    else
                    {
                        if (sb.Length == 0)
                        {
                            sb.Append('.');
                        }

                        sb.Append('[').Append(Quote(key)).Append(']');
                    }

                    break;
            }
        }

        return style == PathStyle.Jq && sb.Length == 0 ? "." : sb.ToString();
    }

    // JS: letters, digits, _ and $, not starting with a digit (Unicode letters are valid identifiers too).
    private static bool IsJsIdentifier(string s) =>
        s.Length > 0 && (char.IsLetter(s[0]) || s[0] is '_' or '$') && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');

    // jq's .name shorthand only takes ASCII letters, digits and _ (not starting with a digit).
    private static bool IsJqIdentifier(string s) =>
        s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_') && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    // A double-quoted string literal valid in both JS and jq.
    private static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case < ' ': sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: sb.Append(c); break;
            }
        }

        return sb.Append('"').ToString();
    }
}
