using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DevTools.Core.Json;

namespace DevTools.Core.Diff;

/// <summary>What the JSON-aware comparison ignores.</summary>
/// <param name="IgnoreKeyOrder">Objects with the same members in another order are equal (and keys are sorted in the panes).</param>
/// <param name="IgnoreArrayOrder">Arrays with the same items in another order are equal (and items are sorted in the panes).</param>
public sealed record JsonDiffOptions(bool IgnoreKeyOrder = true, bool IgnoreArrayOrder = false);

public enum DiffSide
{
    Left,
    Right,
}

public enum JsonChangeKind
{
    Modified,
    Removed,
    Added,

    /// <summary>Same members, another order (reported only when key order is not ignored).</summary>
    Reordered,
}

/// <summary>
/// One semantic change, by JSONPath: <c>~ $.Logging.LogLevel.Default "Information" → "Warning"</c>.
/// </summary>
/// <param name="Kind">What happened at the path.</param>
/// <param name="Path">JSONPath of the value, e.g. <c>$.Checkout.CircuitBreaker</c>.</param>
/// <param name="Before">The left value as shown (compact preview for objects and arrays), or null when added.</param>
/// <param name="After">The right value as shown, or null when removed.</param>
/// <param name="LeftLine">1-based line of the value in the normalised left text (its parent's line when it is not there).</param>
/// <param name="RightLine">1-based line in the normalised right text, likewise.</param>
public sealed record JsonChange(JsonChangeKind Kind, string Path, string? Before, string? After, int LeftLine, int RightLine);

/// <summary>The result of <see cref="JsonDiff.Compute"/>: changes by path, or the first side that does not parse.</summary>
// DEV NOTE: the same closed-union shape as Base64's DecodeResult and RegexRunResult: TypeScript's
// `{ kind: "ok", ... } | { kind: "invalid", ... }`, here an abstract record with a private constructor.
public abstract record JsonDiffResult
{
    private JsonDiffResult()
    {
    }

    /// <param name="Changes">Modified first, then removed, then added (each in document order), as the mockup lists them.</param>
    /// <param name="ReorderedKeys">Members that only moved inside their object (hidden when key order is ignored).</param>
    /// <param name="LeftNormalized">The left side re-indented with 2 spaces (keys sorted when key order is ignored).</param>
    /// <param name="RightNormalized">The right side, likewise.</param>
    public sealed record Ok(IReadOnlyList<JsonChange> Changes, int ReorderedKeys, string LeftNormalized, string RightNormalized) : JsonDiffResult;

    /// <summary>A side is empty or not valid JSON; JSON-aware mode is paused.</summary>
    public sealed record Invalid(DiffSide Side, JsonSyntaxError Error) : JsonDiffResult;
}

/// <summary>
/// Compares two JSON texts by value. Parse errors come back as <see cref="JsonDiffResult.Invalid"/> values with the
/// line and column, never as exceptions. Comments and trailing commas are accepted (appsettings files have them).
/// </summary>
/// <remarks>
/// Parsing uses the shared <see cref="JsonSource"/> parser (v1.1.0) rather than <c>JsonDocument</c>: its errors are
/// worded like the Validator's and its positions are UTF-16 columns, as Monaco counts them.
/// </remarks>
public static class JsonDiff
{
    private static readonly JsonSourceOptions _parse = new(AllowComments: true, AllowTrailingCommas: true);

    // DEV NOTE: the default encoder escapes every non-ASCII character ("ü" → "ü"); the relaxed one only escapes
    // what JSON requires, like Go's json.Marshal with SetEscapeHTML(false).
    private static readonly JsonSerializerOptions _strings = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const int PreviewLength = 60;

    public static JsonDiffResult Compute(string left, string right, JsonDiffOptions o, CancellationToken ct = default)
    {
        if (Parse(left, ct) is not { } a)
        {
            return new JsonDiffResult.Invalid(DiffSide.Left, Error(left, ct));
        }

        if (Parse(right, ct) is not { } b)
        {
            return new JsonDiffResult.Invalid(DiffSide.Right, Error(right, ct));
        }

        var (leftText, leftLines) = Writer.Write(a, o);
        var (rightText, rightLines) = Writer.Write(b, o);
        var compare = new Comparer(o, leftLines, rightLines);
        compare.Diff("$", a, b);
        var changes = compare.Changes
            .Select((c, i) => (c, i))
            .OrderBy(x => x.c.Kind).ThenBy(x => x.i) // stable: kind, then document order
            .Select(x => x.c)
            .ToList();
        return new JsonDiffResult.Ok(changes, compare.Reordered, leftText, rightText);
    }

    private static Value? Parse(string text, CancellationToken ct)
    {
        var parsed = JsonSource.Parse(text, _parse, ct);
        return parsed is { IsValid: true, Tree: { } tree } ? Build(tree, tree.Root) : null;
    }

    private static JsonSyntaxError Error(string text, CancellationToken ct) =>
        JsonSource.Parse(text, _parse, ct).Error ?? new JsonSyntaxError(new TextPosition(1, 1), "empty", "The text is empty", null);

    // ---------- values ----------

    /// <summary>A parsed value with its canonical text (keys and numbers normalised), used for equality and sorting.</summary>
    private sealed class Value
    {
        public JsonNodeKind Kind;
        public string Scalar = ""; // canonical text of a string, number or literal
        public List<(string Key, Value Value)> Members = [];
        public List<Value> Items = [];

        // One Compute call uses one set of options, so one cached text is enough.
        private string? _canonical;

        public string Canonical(JsonDiffOptions o) => _canonical ??= Build(o);

        private string Build(JsonDiffOptions o)
        {
            switch (Kind)
            {
                case JsonNodeKind.Object:
                    var members = Writer.Order(this, o).Select(m => Encode(m.Key) + ":" + m.Value.Canonical(o));
                    return "{" + string.Join(",", members) + "}";
                case JsonNodeKind.Array:
                    var items = Writer.Order(Items, o).Select(i => Items[i].Canonical(o));
                    return "[" + string.Join(",", items) + "]";
                default:
                    return Scalar;
            }
        }
    }

    private static Value Build(JsonSourceTree tree, JsonNodeRef node)
    {
        var value = new Value { Kind = tree.Kind(node) };
        switch (value.Kind)
        {
            case JsonNodeKind.Object:
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in tree.Children(node))
                {
                    var key = tree.PropertyName(child) ?? "";
                    // Duplicate keys: the last one wins, as in JavaScript's JSON.parse.
                    if (!keys.Add(key))
                    {
                        value.Members.RemoveAll(m => m.Key == key);
                    }

                    value.Members.Add((key, Build(tree, child)));
                }

                break;
            case JsonNodeKind.Array:
                foreach (var child in tree.Children(node))
                {
                    value.Items.Add(Build(tree, child));
                }

                break;
            case JsonNodeKind.String:
                var raw = tree.RawText(node);
                value.Scalar = Encode(JsonStrings.Decode(raw.AsSpan(1, raw.Length - 2)));
                break;
            case JsonNodeKind.Number:
                value.Scalar = Number(tree.RawText(node));
                break;
            default:
                value.Scalar = tree.RawText(node);
                break;
        }

        return value;
    }

    private static string Encode(string s) => JsonSerializer.Serialize(s, _strings);

    // 1.0, 1 and 1e0 are the same number. decimal keeps trailing zeros (1.0m prints "1.0"), so dividing by 1.000…
    // drops them. Numbers outside decimal's range compare as doubles; anything else stays as typed.
    private static string Number(string raw)
    {
        const NumberStyles style = NumberStyles.Float;
        if (decimal.TryParse(raw, style, CultureInfo.InvariantCulture, out var d))
        {
            return (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
        }

        return double.TryParse(raw, style, CultureInfo.InvariantCulture, out var f) && double.IsFinite(f)
            ? f.ToString("R", CultureInfo.InvariantCulture)
            : raw;
    }

    // ---------- comparing ----------

    private sealed class Comparer(JsonDiffOptions o, Dictionary<string, int> leftLines, Dictionary<string, int> rightLines)
    {
        public List<JsonChange> Changes { get; } = [];

        public int Reordered { get; private set; }

        public void Diff(string path, Value a, Value b)
        {
            if (a.Kind == JsonNodeKind.Object && b.Kind == JsonNodeKind.Object)
            {
                Objects(path, a, b);
                return;
            }

            if (a.Canonical(o) == b.Canonical(o))
            {
                return;
            }

            if (a.Kind == JsonNodeKind.Array && b.Kind == JsonNodeKind.Array)
            {
                Arrays(path, a, b);
                return;
            }

            Add(JsonChangeKind.Modified, path, a, b);
        }

        private void Objects(string path, Value a, Value b)
        {
            var right = b.Members.ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal);
            var left = a.Members.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, value) in a.Members)
            {
                var child = JsonPaths.Property(path, key);
                if (right.TryGetValue(key, out var other))
                {
                    Diff(child, value, other);
                }
                else
                {
                    Add(JsonChangeKind.Removed, child, value, null);
                }
            }

            foreach (var (key, value) in b.Members.Where(m => !left.Contains(m.Key)))
            {
                Add(JsonChangeKind.Added, JsonPaths.Property(path, key), null, value);
            }

            // Members on both sides that changed place: all of them minus the longest run still in order.
            var positions = b.Members.Select((m, i) => (m.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
            var order = a.Members.Where(m => positions.ContainsKey(m.Key)).Select(m => positions[m.Key]).ToList();
            var moved = order.Count - LongestIncreasing(order);
            if (moved == 0)
            {
                return;
            }

            Reordered += moved;
            if (!o.IgnoreKeyOrder)
            {
                var before = string.Join(", ", a.Members.Where(m => positions.ContainsKey(m.Key)).Select(m => m.Key));
                var after = string.Join(", ", b.Members.Where(m => left.Contains(m.Key)).Select(m => m.Key));
                Changes.Add(new JsonChange(JsonChangeKind.Reordered, path, before, after, Line(leftLines, path), Line(rightLines, path)));
            }
        }

        private void Arrays(string path, Value a, Value b)
        {
            if (!o.IgnoreArrayOrder)
            {
                var common = Math.Min(a.Items.Count, b.Items.Count);
                for (var i = 0; i < common; i++)
                {
                    Diff(JsonPaths.Index(path, i), a.Items[i], b.Items[i]);
                }

                for (var i = common; i < a.Items.Count; i++)
                {
                    Add(JsonChangeKind.Removed, JsonPaths.Index(path, i), a.Items[i], null);
                }

                for (var i = common; i < b.Items.Count; i++)
                {
                    Add(JsonChangeKind.Added, JsonPaths.Index(path, i), null, b.Items[i]);
                }

                return;
            }

            // Order ignored: match equal items as a multiset; what is left over was removed or added.
            var pool = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (var j = 0; j < b.Items.Count; j++)
            {
                var key = b.Items[j].Canonical(o);
                if (!pool.TryGetValue(key, out var queue))
                {
                    pool[key] = queue = new Queue<int>();
                }

                queue.Enqueue(j);
            }

            for (var i = 0; i < a.Items.Count; i++)
            {
                if (pool.TryGetValue(a.Items[i].Canonical(o), out var queue) && queue.Count > 0)
                {
                    queue.Dequeue();
                }
                else
                {
                    Add(JsonChangeKind.Removed, JsonPaths.Index(path, i), a.Items[i], null);
                }
            }

            foreach (var j in pool.Values.SelectMany(q => q).Order())
            {
                Add(JsonChangeKind.Added, JsonPaths.Index(path, j), null, b.Items[j]);
            }
        }

        private void Add(JsonChangeKind kind, string path, Value? before, Value? after) =>
            Changes.Add(new JsonChange(kind, path, before is null ? null : Preview(before), after is null ? null : Preview(after),
                Line(leftLines, path), Line(rightLines, path)));

        // The line of a path, or of its nearest ancestor that exists on that side.
        private static int Line(Dictionary<string, int> lines, string path)
        {
            var segments = JsonPaths.ParseJsonPath(path).ToList();
            while (true)
            {
                if (lines.TryGetValue(path, out var line))
                {
                    return line;
                }

                if (segments.Count == 0)
                {
                    return 1;
                }

                segments.RemoveAt(segments.Count - 1);
                path = ToPath(segments);
            }
        }

        private static string ToPath(List<string> segments)
        {
            var path = "$";
            foreach (var s in segments)
            {
                path = s.Length > 0 && s.All(char.IsAsciiDigit) ? JsonPaths.Index(path, int.Parse(s, CultureInfo.InvariantCulture)) : JsonPaths.Property(path, s);
            }

            return path;
        }

        private static int LongestIncreasing(List<int> values)
        {
            var tails = new List<int>();
            foreach (var v in values)
            {
                var i = tails.BinarySearch(v);
                i = i < 0 ? ~i : i;
                if (i == tails.Count)
                {
                    tails.Add(v);
                }
                else
                {
                    tails[i] = v;
                }
            }

            return tails.Count;
        }
    }

    // "{ FailureThreshold: 5, BreakSeconds: 30 }", "[3 items]", or the scalar; cut at 60 characters.
    private static string Preview(Value v)
    {
        var text = v.Kind switch
        {
            JsonNodeKind.Object when v.Members.Count == 0 => "{}",
            JsonNodeKind.Object => "{ " + string.Join(", ", v.Members.Select(m => m.Key + ": " + Short(m.Value))) + " }",
            JsonNodeKind.Array => Short(v),
            _ => v.Scalar,
        };
        return text.Length > PreviewLength ? text[..(PreviewLength - 1)] + "…" : text;

        static string Short(Value v) => v.Kind switch
        {
            JsonNodeKind.Object => v.Members.Count == 0 ? "{}" : "{…}",
            JsonNodeKind.Array => v.Items.Count == 1 ? "[1 item]" : $"[{v.Items.Count} items]",
            _ => v.Scalar,
        };
    }

    // ---------- normalised text ----------

    /// <summary>Writes a value with 2-space indentation and records the line of every path.</summary>
    private sealed class Writer
    {
        private readonly StringBuilder _sb = new();
        private readonly Dictionary<string, int> _lines = new(StringComparer.Ordinal);
        private readonly JsonDiffOptions _o;
        private int _line = 1;

        private Writer(JsonDiffOptions o) => _o = o;

        public static (string Text, Dictionary<string, int> Lines) Write(Value root, JsonDiffOptions o)
        {
            var w = new Writer(o);
            w.Value("$", root, 0);
            w._sb.Append('\n');
            return (w._sb.ToString(), w._lines);
        }

        public static IEnumerable<(string Key, Value Value)> Order(Value obj, JsonDiffOptions o) =>
            o.IgnoreKeyOrder ? obj.Members.OrderBy(m => m.Key, StringComparer.Ordinal) : obj.Members;

        /// <summary>Item indexes in output order: as typed, or by canonical text when array order is ignored.</summary>
        public static IEnumerable<int> Order(List<Value> items, JsonDiffOptions o) =>
            o.IgnoreArrayOrder ? Enumerable.Range(0, items.Count).OrderBy(i => items[i].Canonical(o), StringComparer.Ordinal) : Enumerable.Range(0, items.Count);

        private void Value(string path, Value v, int depth)
        {
            _lines[path] = _line;
            switch (v.Kind)
            {
                case JsonNodeKind.Object when v.Members.Count > 0:
                    _sb.Append('{');
                    var first = true;
                    foreach (var (key, value) in Order(v, _o))
                    {
                        Separator(ref first, depth + 1);
                        _sb.Append(Encode(key)).Append(": ");
                        Value(JsonPaths.Property(path, key), value, depth + 1);
                    }

                    NewLine(depth);
                    _sb.Append('}');
                    break;
                case JsonNodeKind.Array when v.Items.Count > 0:
                    _sb.Append('[');
                    var firstItem = true;
                    foreach (var i in Order(v.Items, _o))
                    {
                        Separator(ref firstItem, depth + 1);
                        Value(JsonPaths.Index(path, i), v.Items[i], depth + 1);
                    }

                    NewLine(depth);
                    _sb.Append(']');
                    break;
                case JsonNodeKind.Object:
                    _sb.Append("{}");
                    break;
                case JsonNodeKind.Array:
                    _sb.Append("[]");
                    break;
                default:
                    _sb.Append(v.Scalar);
                    break;
            }
        }

        private void Separator(ref bool first, int depth)
        {
            if (!first)
            {
                _sb.Append(',');
            }

            first = false;
            NewLine(depth);
        }

        private void NewLine(int depth)
        {
            _sb.Append('\n').Append(' ', depth * 2);
            _line++;
        }
    }
}
