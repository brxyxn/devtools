using System.Diagnostics;
using System.Globalization;
using System.Text;
using DevTools.Core.Json;

namespace DevTools.Core.JsonViewer;

/// <summary>
/// A parsed JSON document as a flat array of nodes, built once per parse: the tree rows, fold state, paths and the
/// search all work from it. Nodes keep offsets into the source, never copies of it, so viewing changes nothing and
/// every value can still be shown exactly as written.
/// </summary>
/// <remarks>
/// The spec suggested reading with <c>Utf8JsonReader</c>. The shared <see cref="JsonSource"/> parser (v1.1.0) already
/// records every node with UTF-16 offsets that match the editor, and its syntax errors are the Validator's (same
/// message, line and column), so the viewer builds on it and only reshapes its tree.
/// </remarks>
// DEV NOTE: the nodes are a JsonNode[] of structs (a Go []Node, not []*Node). Children are found without per-node
// lists: in text order a node's whole subtree is the id range [id, _subtreeEnd[id]), so "skip this subtree" is one
// array read — the trick that makes VisibleRows and Expand all cheap on millions of nodes.
public sealed class JsonDocumentIndex
{
    private readonly string _text;
    private readonly JsonNode[] _nodes;
    private readonly int[] _subtreeEnd;
    private readonly int[] _lineStarts;
    private readonly Lazy<SearchIndex> _search;

    private JsonDocumentIndex(string text, JsonNode[] nodes, int[] subtreeEnd, int[] lineStarts, int maxDepth)
    {
        _text = text;
        _nodes = nodes;
        _subtreeEnd = subtreeEnd;
        _lineStarts = lineStarts;
        MaxDepth = maxDepth;
        SizeBytes = Encoding.UTF8.GetByteCount(text);
        // DEV NOTE: Lazy<T> is Go's sync.OnceValue — the search index is built on the first search, not with the tree.
        _search = new Lazy<SearchIndex>(() => SearchIndex.Build(this));
    }

    /// <summary>Every value, in text order. The root is <c>Nodes[0]</c>.</summary>
    public IReadOnlyList<JsonNode> Nodes => _nodes;

    /// <summary>The deepest node's depth (the root is 0).</summary>
    public int MaxDepth { get; }

    /// <summary>The source size in UTF-8 bytes.</summary>
    public long SizeBytes { get; }

    /// <summary>Lines as an editor counts them.</summary>
    public int Lines => _lineStarts.Length;

    /// <summary>The source text the offsets point into.</summary>
    public string Text => _text;

    /// <summary>
    /// Parses <paramref name="text"/> and indexes it. Bad JSON is a result, not an exception: the error is the shared
    /// parser's (same as the Validator's), plus the brackets left open when the text just stops.
    /// </summary>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled.</exception>
    public static JsonTreeBuildResult Build(string text, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var parse = JsonSource.Parse(text, JsonSourceOptions.Strict, ct);
        if (parse.IsEmpty)
        {
            return new JsonTreeBuildResult(null, null, [], false, watch.Elapsed);
        }

        if (parse.Error is { } error)
        {
            var unclosed = error.Code == "unexpected-end" ? UnclosedBrackets(text) : [];
            return new JsonTreeBuildResult(null, error, unclosed, unclosed.Count > 0, watch.Elapsed);
        }

        var index = FromTree(text, parse.Tree!, ct);
        return new JsonTreeBuildResult(index, null, [], false, watch.Elapsed);
    }

    // Reshapes the parser's linked tree (first child / next sibling) into the flat node array.
    private static JsonDocumentIndex FromTree(string text, JsonSourceTree tree, CancellationToken ct)
    {
        var count = tree.NodeCount;
        var parent = new int[count];
        var depth = new int[count];
        var index = new int[count];
        var children = new int[count];
        parent[0] = -1;
        index[0] = -1;
        var maxDepth = 0;
        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            // Parents come before their children in text order, so depth[i] is already known here.
            var k = 0;
            for (var c = tree.NodeAt(i).FirstChild; c >= 0; c = tree.NodeAt(c).NextSibling)
            {
                parent[c] = i;
                depth[c] = depth[i] + 1;
                index[c] = k++;
                maxDepth = Math.Max(maxDepth, depth[c]);
            }

            children[i] = k;
        }

        // A subtree ends where its last descendant's subtree ends: fill from the back, pushing ends up to parents.
        var subtreeEnd = new int[count];
        for (var i = count - 1; i >= 0; i--)
        {
            subtreeEnd[i] = Math.Max(subtreeEnd[i], i + 1);
            if (parent[i] >= 0)
            {
                subtreeEnd[parent[i]] = Math.Max(subtreeEnd[parent[i]], subtreeEnd[i]);
            }
        }

        // Starts only grow in text order, so one forward sweep over the line table gives every line and column.
        var lineStarts = TextLines.LineStarts(text);
        var nodes = new JsonNode[count];
        var line = 0;
        for (var i = 0; i < count; i++)
        {
            var n = tree.NodeAt(i);
            while (line + 1 < lineStarts.Length && lineStarts[line + 1] <= n.Start)
            {
                line++;
            }

            var at = new TextPosition(line + 1, n.Start - lineStarts[line] + 1);
            var keyLength = n.KeyStart < 0 ? 0 : n.KeyEnd - n.KeyStart;
            nodes[i] = new JsonNode(i, parent[i], depth[i], n.Kind, children[i], n.KeyStart, keyLength, index[i], n.Start, n.End - n.Start, at);
        }

        return new JsonDocumentIndex(text, nodes, subtreeEnd, lineStarts, maxDepth);
    }

    // The brackets still open where the text ends. Only called for "unexpected end of input", so everything before
    // the end is valid JSON and a simple scan (skipping strings) is enough.
    private static List<OpenBracket> UnclosedBrackets(string text)
    {
        var stack = new List<int>();
        var i = 0;
        while (i < text.Length)
        {
            var next = text.AsSpan(i).IndexOfAny("{[]}\"");
            if (next < 0)
            {
                break;
            }

            i += next;
            switch (text[i])
            {
                case '{' or '[':
                    stack.Add(i);
                    i++;
                    break;
                case '}' or ']':
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    i++;
                    break;
                default: // a string: jump past its closing quote
                    i++;
                    while (i < text.Length)
                    {
                        var stop = text.AsSpan(i).IndexOfAny('"', '\\');
                        if (stop < 0)
                        {
                            i = text.Length;
                            break;
                        }

                        i += stop;
                        if (text[i] == '\\')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    break;
            }
        }

        var lineStarts = TextLines.LineStarts(text);
        return stack.Select(offset => new OpenBracket(text[offset], TextLines.PositionAt(lineStarts, offset))).ToList();
    }

    // ---------- reading nodes ----------

    /// <summary>The decoded key of an object member, exactly as written (<c>created_at</c>, <c>_links</c>, <c>""</c>); <c>""</c> when the node has no key.</summary>
    public string KeyOf(int id)
    {
        var n = _nodes[id];
        return n.HasKey ? JsonStrings.Decode(_text.AsSpan(n.KeyStart + 1, n.KeyLength - 2)) : "";
    }

    /// <summary>The key token as written in the source, quotes and escapes included; <c>""</c> when there is none.</summary>
    public string RawKey(int id)
    {
        var n = _nodes[id];
        return n.HasKey ? _text.Substring(n.KeyStart, n.KeyLength) : "";
    }

    /// <summary>The value's source text, untouched: <c>89.0</c> stays <c>89.0</c>, <c>"\n"</c> keeps its backslash.</summary>
    public string RawText(int id)
    {
        var n = _nodes[id];
        return _text.Substring(n.RawStart, n.RawLength);
    }

    /// <summary>The value's source text as a span (no copy).</summary>
    public ReadOnlySpan<char> RawSpan(int id)
    {
        var n = _nodes[id];
        return _text.AsSpan(n.RawStart, n.RawLength);
    }

    /// <summary>The value's size in UTF-8 bytes (a container's from its opening to its closing bracket).</summary>
    public long RawBytes(int id) => Encoding.UTF8.GetByteCount(RawSpan(id));

    /// <summary>One past the last id in the node's subtree: the descendants of <paramref name="id"/> are <c>id+1 … SubtreeEnd(id)-1</c>.</summary>
    public int SubtreeEnd(int id) => _subtreeEnd[id];

    /// <summary>The direct children, in order.</summary>
    public IEnumerable<int> Children(int id)
    {
        var end = _subtreeEnd[id];
        for (var c = id + 1; c < end; c = _subtreeEnd[c])
        {
            yield return c;
        }
    }

    /// <summary>The ancestors from the root down to the parent (empty for the root).</summary>
    public IReadOnlyList<int> Ancestors(int id)
    {
        var list = new List<int>();
        for (var p = _nodes[id].Parent; p >= 0; p = _nodes[p].Parent)
        {
            list.Add(p);
        }

        list.Reverse();
        return list;
    }

    /// <summary>The 0-based offset of a 1-based line and column, clamped to the text.</summary>
    public int OffsetOf(TextPosition at)
    {
        var line = Math.Clamp(at.Line, 1, _lineStarts.Length) - 1;
        return Math.Clamp(_lineStarts[line] + at.Column - 1, 0, _text.Length);
    }

    /// <summary>Line and column of a 0-based offset.</summary>
    public TextPosition PositionAt(int offset) => TextLines.PositionAt(_lineStarts, Math.Clamp(offset, 0, _text.Length));

    /// <summary>
    /// The innermost node at an editor caret. A member's key counts as part of the member, and a caret right after a
    /// value (before its comma) still selects it. Whitespace between values gives the enclosing container.
    /// </summary>
    public int NodeAt(TextPosition caret)
    {
        var offset = OffsetOf(caret);

        // Last node whose (key or value) start is at or before the caret; starts grow with the id.
        int lo = 0, hi = _nodes.Length - 1, found = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (Start(mid) <= offset)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        // That node, or the nearest ancestor whose span still reaches the caret.
        for (var id = found; id >= 0; id = _nodes[id].Parent)
        {
            var n = _nodes[id];
            if (Start(id) <= offset && offset <= n.RawStart + n.RawLength)
            {
                return id;
            }
        }

        return 0;
    }

    private int Start(int id) => _nodes[id].HasKey ? _nodes[id].KeyStart : _nodes[id].RawStart;

    /// <summary>
    /// The node at a JSONPath this app wrote (<c>$</c>, <c>.name</c>, <c>[3]</c>, <c>['any name']</c>), or null when the
    /// document has no such node. With duplicate keys, the first member of that name.
    /// </summary>
    public int? FindByPath(string jsonPath)
    {
        if (!jsonPath.StartsWith('$'))
        {
            return null;
        }

        var id = 0;
        foreach (var segment in JsonPaths.ParseJsonPath(jsonPath))
        {
            int? next = null;
            switch (_nodes[id].Kind)
            {
                case JsonNodeKind.Array:
                    if (int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var item) && item < _nodes[id].ChildCount)
                    {
                        var c = id + 1;
                        for (var k = 0; k < item; k++)
                        {
                            c = _subtreeEnd[c];
                        }

                        next = c;
                    }

                    break;
                case JsonNodeKind.Object:
                    foreach (var c in Children(id))
                    {
                        if (KeyOf(c) == segment)
                        {
                            next = c;
                            break;
                        }
                    }

                    break;
            }

            if (next is null)
            {
                return null;
            }

            id = next.Value;
        }

        return id;
    }

    // ---------- search ----------

    /// <summary>
    /// Case-insensitive substring search over decoded keys, decoded string values and number / literal source text.
    /// The text is lower-cased once (on the first search) into one buffer per scope, so a query is a single
    /// vectorised scan of that buffer: linear in the document, never per node per node.
    /// </summary>
    public SearchResult Search(string query, SearchScope scope, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        if (query.Length == 0)
        {
            return SearchResult.None with { Elapsed = watch.Elapsed };
        }

        var index = _search.Value;
        var needle = query.ToLowerInvariant();
        IReadOnlyList<int> ids = scope switch
        {
            SearchScope.Keys => index.Keys.Find(needle, ct),
            SearchScope.Values => index.Values.Find(needle, ct),
            _ => Merge(index.Keys.Find(needle, ct), index.Values.Find(needle, ct)),
        };

        var under = new Dictionary<int, int>();
        foreach (var id in ids)
        {
            for (var p = _nodes[id].Parent; p >= 0; p = _nodes[p].Parent)
            {
                under[p] = under.GetValueOrDefault(p) + 1;
            }
        }

        return new SearchResult(ids, under, watch.Elapsed);
    }

    // Both lists are ascending; a node in both (key and value match) is kept once.
    private static List<int> Merge(List<int> a, List<int> b)
    {
        var merged = new List<int>(a.Count + b.Count);
        int i = 0, j = 0;
        while (i < a.Count || j < b.Count)
        {
            if (j >= b.Count || (i < a.Count && a[i] < b[j]))
            {
                merged.Add(a[i++]);
            }
            else if (i >= a.Count || b[j] < a[i])
            {
                merged.Add(b[j++]);
            }
            else
            {
                merged.Add(a[i++]);
                j++;
            }
        }

        return merged;
    }

    /// <summary>The searchable text, lower-cased once: keys in one buffer, values in another.</summary>
    private sealed class SearchIndex(Haystack keys, Haystack values)
    {
        public Haystack Keys { get; } = keys;
        public Haystack Values { get; } = values;

        public static SearchIndex Build(JsonDocumentIndex doc)
        {
            var keys = new HaystackBuilder(doc._text.Length / 4);
            var values = new HaystackBuilder(doc._text.Length / 2);
            foreach (var n in doc._nodes)
            {
                if (n.HasKey)
                {
                    keys.Add(n.Id, doc._text.AsSpan(n.KeyStart + 1, n.KeyLength - 2), decode: true);
                }

                switch (n.Kind)
                {
                    case JsonNodeKind.String:
                        values.Add(n.Id, doc._text.AsSpan(n.RawStart + 1, n.RawLength - 2), decode: true);
                        break;
                    case JsonNodeKind.Number or JsonNodeKind.True or JsonNodeKind.False or JsonNodeKind.Null:
                        values.Add(n.Id, doc._text.AsSpan(n.RawStart, n.RawLength), decode: false);
                        break;
                }
            }

            return new SearchIndex(keys.Build(), values.Build());
        }
    }

    private sealed class HaystackBuilder(int capacity)
    {
        private readonly StringBuilder _sb = new(Math.Max(16, capacity));
        private readonly List<int> _starts = [];
        private readonly List<int> _ids = [];

        public void Add(int id, ReadOnlySpan<char> raw, bool decode)
        {
            _starts.Add(_sb.Length);
            _ids.Add(id);
            var text = decode && raw.Contains('\\') ? JsonStrings.Decode(raw).AsSpan() : raw;
            // Lower-case into a stack or pooled buffer, then append: no string per value.
            Span<char> lower = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
            text.ToLowerInvariant(lower);
            _sb.Append(lower);
            _sb.Append('\0'); // a separator no query contains, so a hit never spans two values
        }

        public Haystack Build() => new(_sb.ToString(), [.. _starts], [.. _ids]);
    }

    private sealed class Haystack(string text, int[] starts, int[] ids)
    {
        public List<int> Find(string needle, CancellationToken ct)
        {
            var found = new List<int>();
            if (needle.Contains('\0'))
            {
                return found;
            }

            var pos = 0;
            while (pos < text.Length)
            {
                // DEV NOTE: span IndexOf(span) is vectorised (SIMD), like Go's strings.Index — the whole search is
                // a handful of these calls jumping from hit to hit.
                var hit = text.AsSpan(pos).IndexOf(needle, StringComparison.Ordinal);
                if (hit < 0)
                {
                    break;
                }

                var at = pos + hit;
                var segment = Array.BinarySearch(starts, at);
                segment = segment >= 0 ? segment : ~segment - 1;
                found.Add(ids[segment]);
                // Count a value once: continue after its separator.
                pos = segment + 1 < starts.Length ? starts[segment + 1] : text.Length;
                if ((found.Count & 0x3FFF) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }
            }

            return found;
        }
    }
}
