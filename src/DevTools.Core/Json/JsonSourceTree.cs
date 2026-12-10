using System.Text;

namespace DevTools.Core.Json;

/// <summary>A handle to one value in a <see cref="JsonSourceTree"/> (an index into its node array).</summary>
public readonly record struct JsonNodeRef(int Index)
{
    public static readonly JsonNodeRef None = new(-1);

    public bool IsNone => Index < 0;
}

/// <summary>
/// The values of a parsed text and where each one is, without copying any of them: a node is a kind, a span in
/// the original text and links to its children. Used to turn a schema result (a JSON Pointer) back into a line
/// and column, and by later tools (Viewer, Normalizer) to walk the document.
/// </summary>
// DEV NOTE: nodes are structs in one flat List, linked by index, instead of one object per value. For a 10 MB
// file that is a few big arrays instead of millions of small heap objects, which the garbage collector would
// have to trace — the same trick as a Go slice of structs instead of a slice of pointers.
public sealed class JsonSourceTree
{
    internal struct Node
    {
        public JsonNodeKind Kind;
        public int Start; // offset of the first char ('{', '"', digit …)
        public int End; // offset after the last char
        public int KeyStart; // object members: offset of the key's opening quote, else -1
        public int KeyEnd;
        public int FirstChild;
        public int NextSibling;
    }

    private readonly string _text;
    private readonly List<Node> _nodes;
    private int[]? _lineStarts;

    internal JsonSourceTree(string text, List<Node> nodes, int maxDepth)
    {
        _text = text;
        _nodes = nodes;
        MaxDepth = maxDepth;
    }

    public JsonNodeRef Root => _nodes.Count > 0 ? new JsonNodeRef(0) : JsonNodeRef.None;

    public int NodeCount => _nodes.Count;

    public int MaxDepth { get; }

    /// <summary>The parsed text (for writers in this assembly that copy slices of it).</summary>
    internal string Text => _text;

    /// <summary>A node by index, for walks that need its offsets (a copy: <see cref="Node"/> is a struct).</summary>
    internal Node NodeAt(int index) => _nodes[index];

    public JsonNodeKind Kind(JsonNodeRef node) => _nodes[node.Index].Kind;

    /// <summary>Offset and length of the value in the original text (strings include their quotes).</summary>
    public (int Start, int Length) Span(JsonNodeRef node)
    {
        var n = _nodes[node.Index];
        return (n.Start, n.End - n.Start);
    }

    /// <summary>The value exactly as typed: <c>89.0</c> stays <c>89.0</c>, <c>"\n"</c> keeps its backslash.</summary>
    public string RawText(JsonNodeRef node)
    {
        var (start, length) = Span(node);
        return _text.Substring(start, length);
    }

    /// <summary>The children of an object or array, in order. Empty for scalars.</summary>
    public IEnumerable<JsonNodeRef> Children(JsonNodeRef node)
    {
        for (var i = _nodes[node.Index].FirstChild; i >= 0; i = _nodes[i].NextSibling)
        {
            yield return new JsonNodeRef(i);
        }
    }

    /// <summary>The decoded property name of an object member, or null for array items and the root.</summary>
    public string? PropertyName(JsonNodeRef node)
    {
        var n = _nodes[node.Index];
        return n.KeyStart < 0 ? null : JsonStrings.Decode(_text.AsSpan(n.KeyStart + 1, n.KeyEnd - n.KeyStart - 2));
    }

    /// <summary>Line and column where the value starts.</summary>
    public TextPosition PositionOf(JsonNodeRef node) => PositionAt(_nodes[node.Index].Start);

    /// <summary>
    /// Line and column of the value at a JSONPath such as <c>$.items[2].price</c> or <c>$['a b'][0]</c>.
    /// When the path does not exist, the position of the deepest value that does.
    /// </summary>
    public TextPosition PositionOf(string jsonPath) => PositionOf(Find(JsonPaths.ParseJsonPath(jsonPath)).Node);

    /// <summary>
    /// Follows path segments (property names, or array indexes as text) from the root. Returns the deepest node
    /// reached and whether the whole path matched.
    /// </summary>
    public (JsonNodeRef Node, bool Found) Find(IReadOnlyList<string> segments)
    {
        var node = Root;
        if (node.IsNone)
        {
            return (node, false);
        }

        foreach (var segment in segments)
        {
            var next = Child(node, segment);
            if (next.IsNone)
            {
                return (node, false);
            }

            node = next;
        }

        return (node, true);
    }

    /// <summary>The member named <paramref name="segment"/> of an object, or the item at that index of an array; else <see cref="JsonNodeRef.None"/>.</summary>
    public JsonNodeRef Child(JsonNodeRef node, string segment)
    {
        switch (Kind(node))
        {
            case JsonNodeKind.Array:
                if (!int.TryParse(segment, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                {
                    return JsonNodeRef.None;
                }

                return Children(node).Skip(index).FirstOrDefault(JsonNodeRef.None);
            case JsonNodeKind.Object:
                // Duplicate keys: the last one wins, as in System.Text.Json's JsonDocument lookups and JS.
                var found = JsonNodeRef.None;
                foreach (var child in Children(node))
                {
                    if (PropertyName(child) == segment)
                    {
                        found = child;
                    }
                }

                return found;
            default:
                return JsonNodeRef.None;
        }
    }

    /// <summary>Converts an offset in the text to a line and column (binary search over line starts).</summary>
    public TextPosition PositionAt(int offset)
    {
        _lineStarts ??= TextLines.LineStarts(_text);
        return TextLines.PositionAt(_lineStarts, offset);
    }
}

/// <summary>Line arithmetic shared by the parser and the tree. A line ends at <c>\n</c>, <c>\r\n</c> or a lone <c>\r</c>, as in Monaco.</summary>
public static class TextLines
{
    public static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }

    public static TextPosition PositionAt(int[] lineStarts, int offset)
    {
        // DEV NOTE: Array.BinarySearch returns the bitwise complement (~) of the insertion point when the value is
        // missing — like Go's sort.SearchInts, but folded into one int.
        var i = Array.BinarySearch(lineStarts, offset);
        var line = i >= 0 ? i : ~i - 1;
        return new TextPosition(line + 1, offset - lineStarts[line] + 1);
    }

    /// <summary>Scans from the start; fine for one position (an error), use <see cref="LineStarts"/> for many.</summary>
    public static TextPosition PositionAt(string text, int offset)
    {
        int line = 1, lineStart = 0;
        for (var i = 0; i < offset && i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(line, offset - lineStart + 1);
    }

    /// <summary>The offset of a 1-based line and column, clamped to the text.</summary>
    public static int OffsetOf(string text, TextPosition at)
    {
        int line = 1, i = 0;
        while (line < at.Line && i < text.Length)
        {
            var c = text[i++];
            if (c == '\n' || (c == '\r' && (i >= text.Length || text[i] != '\n')))
            {
                line++;
            }
        }

        return Math.Min(i + at.Column - 1, text.Length);
    }

    /// <summary>Number of lines as an editor shows them (an empty text has one).</summary>
    public static int Count(string text) => LineStarts(text).Length;
}

/// <summary>JSON string escapes.</summary>
public static class JsonStrings
{
    /// <summary>Decodes the inside of a valid JSON string literal (without its quotes).</summary>
    public static string Decode(ReadOnlySpan<char> raw)
    {
        if (raw.IndexOf('\\') < 0)
        {
            return raw.ToString();
        }

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c != '\\' || i + 1 >= raw.Length)
            {
                sb.Append(c);
                continue;
            }

            var e = raw[++i];
            switch (e)
            {
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u' when i + 4 < raw.Length:
                    sb.Append((char)Convert.ToInt32(raw.Slice(i + 1, 4).ToString(), 16));
                    i += 4;
                    break;
                default: sb.Append(e); break; // \" \\ \/
            }
        }

        return sb.ToString();
    }
}
