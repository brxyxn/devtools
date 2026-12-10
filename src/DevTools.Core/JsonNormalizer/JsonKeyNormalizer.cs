using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DevTools.Core.Json;

namespace DevTools.Core.JsonNormalizer;

/// <summary>
/// Renames every property name of a JSON document to PascalCase, camelCase or snake_case. Only key tokens are
/// rewritten: every other char of the input (whitespace, values, escapes, array order) is copied unchanged, so line
/// numbers of the output match the input. Every rename is reported, and key collisions are resolved without losing
/// a value.
/// </summary>
/// <remarks>
/// Why the shared <see cref="JsonSource"/> parser and not <c>Utf8JsonReader</c>, as the spec suggested: as in v1.1.0
/// and v1.2.0, errors must read the same in every JSON tool, and positions must be the editor's UTF-16 columns. The
/// parser's tree already holds each key's span in the original string, so the output is spliced from slices of
/// that string (a <c>ReadOnlySpan&lt;char&gt;</c> is Go's sub-slice <c>s[a:b]</c>: no copy until it is appended).
/// </remarks>
public static class JsonKeyNormalizer
{
    /// <summary>Renames the keys of <paramref name="text"/>.</summary>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled.</exception>
    public static NormalizeResult Normalize(string text, NormalizeOptions options, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var parse = JsonSource.Parse(text, JsonSourceOptions.Strict, ct);
        if (parse.IsEmpty)
        {
            return NormalizeResult.Empty with { Elapsed = watch.Elapsed };
        }

        if (parse.Error is { } error)
        {
            return new NormalizeResult(null, [], 0, [], error, watch.Elapsed);
        }

        var run = new Run(parse.Tree!, options, ct);
        return run.Execute() with { Elapsed = watch.Elapsed };
    }

    /// <summary>
    /// The rename table as CSV (RFC 4180): header <c>path,before,after,collision</c>, one row per rename, CRLF line
    /// ends; fields with a comma, quote or line break are quoted, quotes doubled.
    /// </summary>
    public static string RenameMapCsv(IEnumerable<KeyRename> renames)
    {
        var sb = new StringBuilder("path,before,after,collision\r\n");
        foreach (var r in renames)
        {
            sb.Append(Csv(r.Path)).Append(',').Append(Csv(r.Before)).Append(',').Append(Csv(r.After)).Append(',')
              .Append(r.IsCollision ? "true" : "false").Append("\r\n");
        }

        return sb.ToString();

        static string Csv(string field) => field.AsSpan().IndexOfAny(",\"\r\n") < 0
            ? field
            : "\"" + field.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// The name to save output under: input base + <c>.snake.json</c> / <c>.camel.json</c> / <c>.pascal.json</c>.
    /// <c>users-export.json</c> → <c>users-export.snake.json</c>; an earlier case suffix is replaced, not stacked.
    /// </summary>
    public static string OutputFileName(string inputFileName, KeyCase target)
    {
        var name = inputFileName.Trim();
        foreach (var extension in (string[])[".jsonc", ".json", ".txt"])
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^extension.Length];
                break;
            }
        }

        foreach (var suffix in (string[])[".snake", ".camel", ".pascal"])
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        if (name.Length == 0)
        {
            name = "untitled";
        }

        return name + target switch
        {
            KeyCase.Pascal => ".pascal.json",
            KeyCase.Camel => ".camel.json",
            _ => ".snake.json",
        };
    }

    /// <summary>A key as a JSON string literal with minimal escaping: <c>"</c>, <c>\</c> and control chars only.</summary>
    public static string QuoteKey(string key)
    {
        var sb = new StringBuilder(key.Length + 2).Append('"');
        foreach (var c in key)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case < ' ': sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: sb.Append(c); break;
            }
        }

        return sb.Append('"').ToString();
    }

    // One normalize run over a parsed tree. A class (not static methods) because the walk shares a lot of state.
    private sealed class Run(JsonSourceTree tree, NormalizeOptions options, CancellationToken ct)
    {
        private readonly string _text = tree.Text;
        private readonly Dictionary<string, KeyInfo> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);
        private readonly List<Member> _members = [];
        private List<Pending> _renames = [];
        private readonly List<PendingCollision> _collisions = [];

        // Per input node (object members only), set when the key is renamed: the new key, and as a JSON string.
        private string?[] _finalNames = [];
        private string?[] _quoted = [];

        // Per input node (object members only), filled by Splice: where the key is in the input and the output.
        private TextPosition[]? _inputAt;
        private TextPosition[]? _outputAt;
        private int _alreadyInCase;
        private bool _notSnake, _notCamel, _notPascal;
        private int _ticks;

        private Dictionary<string, KeyInfo>.AlternateLookup<ReadOnlySpan<char>> _keysBySpan;

        // A distinct raw key: decoded, converted, and the converted key as a JSON string (null when unchanged).
        private sealed record KeyInfo(string Key, string Target, string? Quoted);

        private readonly record struct Member(int Node, KeyInfo Info);

        private readonly record struct Pending(int Node, string Path, string Before, string After, bool IsCollision);

        private readonly record struct PendingCollision(string Path, string[] InputKeys, string Target, string[] OutputKeys, int ShowNode);

        public NormalizeResult Execute()
        {
            _finalNames = new string?[tree.NodeCount];
            _quoted = new string?[tree.NodeCount];
            _keysBySpan = _keys.GetAlternateLookup<ReadOnlySpan<char>>();
            var root = tree.Root.Index;
            var rootNode = tree.NodeAt(root);
            if (rootNode.Kind == JsonNodeKind.Object)
            {
                Object(root, "$", descend: options.Recursive);
            }
            else if (rootNode.Kind == JsonNodeKind.Array)
            {
                // Top level only: the objects directly inside a root array count as the top level.
                Array(root, "$", objectsDescend: options.Recursive);
            }

            // The walk names an object's own keys before descending into its values; report in text order instead.
            // Node indexes follow the text, so one pass over them puts the renames in order (no sort).
            if (options.Recursive)
            {
                var byNode = new int[tree.NodeCount];
                for (var i = 0; i < _renames.Count; i++)
                {
                    byNode[_renames[i].Node] = i + 1;
                }

                var ordered = new List<Pending>(_renames.Count);
                foreach (var i in byNode)
                {
                    if (i > 0)
                    {
                        ordered.Add(_renames[i - 1]);
                    }
                }

                (_renames, ordered) = (ordered, _renames);
                _collisions.Sort((a, b) => a.ShowNode.CompareTo(b.ShowNode));
            }
            var mixed = _notSnake && _notCamel && _notPascal;
            var stopped = options.Collisions == CollisionRule.Fail && _collisions.Count > 0;
            if (stopped)
            {
                return new NormalizeResult(null, _renames.Select(r => ToRename(r, default)).ToList(), _alreadyInCase,
                    _collisions.Select(c => ToCollision(c, default)).ToList(), null, TimeSpan.Zero)
                { MixedCase = mixed };
            }

            var spliced = Splice();
            string output;
            Func<int, TextPosition> outputAt;
            if (options.SortKeys)
            {
                var indent = JsonFormatter.DetectIndent(_text).Unit switch
                {
                    "\t" => IndentStyle.Tab,
                    "    " => IndentStyle.FourSpaces,
                    _ => IndentStyle.TwoSpaces,
                };
                output = JsonFormatter.Format(spliced, new JsonFormatOptions(JsonLayout.Pretty, indent, SortKeys: true), ct).Output!;
                outputAt = SortedPositions(output);
            }
            else
            {
                output = spliced;
                outputAt = node => _outputAt![node];
            }

            return new NormalizeResult(output, _renames.Select(r => ToRename(r, outputAt(r.Node))).ToList(), _alreadyInCase,
                _collisions.Select(c => ToCollision(c, outputAt(c.ShowNode))).ToList(), null, TimeSpan.Zero)
            { MixedCase = mixed };
        }

        private KeyRename ToRename(Pending r, TextPosition outputAt) =>
            new(r.Path, r.Before, r.After, _inputAt?[r.Node] ?? tree.PositionAt(tree.NodeAt(r.Node).KeyStart), outputAt, r.IsCollision);

        private static KeyCollision ToCollision(PendingCollision c, TextPosition outputAt) =>
            new(c.Path, c.InputKeys, c.Target, c.OutputKeys, outputAt);

        // ---------- walk ----------

        private void Value(int index, string path, bool rename)
        {
            switch (tree.NodeAt(index).Kind)
            {
                case JsonNodeKind.Object:
                    Object(index, path, descend: rename);
                    break;
                case JsonNodeKind.Array:
                    Array(index, path, objectsDescend: rename);
                    break;
            }
        }

        // An array's items: only objects matter. Non-recursive runs reach here only for a root array, whose objects
        // are renamed but not descended into.
        private void Array(int index, string path, bool objectsDescend)
        {
            var i = 0;
            for (var child = tree.NodeAt(index).FirstChild; child >= 0; child = tree.NodeAt(child).NextSibling, i++)
            {
                var kind = tree.NodeAt(child).Kind;
                if (kind == JsonNodeKind.Object)
                {
                    Object(child, JsonPaths.Index(path, i), descend: objectsDescend);
                }
                else if (kind == JsonNodeKind.Array && objectsDescend)
                {
                    Array(child, JsonPaths.Index(path, i), objectsDescend: true);
                }
            }
        }

        // Renames the members of one object, then (if descending) the objects below it. Members go into the shared
        // _members buffer (children append after them and are cut off again), so an object costs no allocation.
        private void Object(int index, string path, bool descend)
        {
            var start = _members.Count;
            for (var child = tree.NodeAt(index).FirstChild; child >= 0; child = tree.NodeAt(child).NextSibling)
            {
                if ((++_ticks & 0x3FFF) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                _members.Add(new Member(child, Key(child)));
            }

            var count = _members.Count - start;
            Resolve(start, count, path);

            if (descend)
            {
                for (var i = start; i < start + count; i++)
                {
                    var member = _members[i];
                    if (tree.NodeAt(member.Node).Kind is JsonNodeKind.Object or JsonNodeKind.Array)
                    {
                        Value(member.Node, JsonPaths.Property(path, member.Info.Key), rename: true);
                    }
                }
            }

            _members.RemoveRange(start, count);
        }

        // Decides each member's output name: its target, or a suffixed or unchanged name when keys collide.
        private void Resolve(int start, int count, string path)
        {
            // DEV NOTE: CollectionsMarshal.AsSpan views the List's backing array as a Span — like taking a Go slice
            // of a slice, no copy. The list must not grow while the span is in use.
            var members = CollectionsMarshal.AsSpan(_members).Slice(start, count);
            Dictionary<string, (string Name, bool Suffixed)>? resolved = HasCollision(members) ? Collide(members, path) : null;

            foreach (var (node, info) in members)
            {
                var (name, suffixed) = resolved is not null && resolved.TryGetValue(info.Key, out var r) ? r : (info.Target, false);
                if (name == info.Key)
                {
                    if (info.Quoted is null)
                    {
                        _alreadyInCase++;
                    }

                    continue;
                }

                _finalNames[node] = name;
                _renames.Add(new Pending(node, path, info.Key, name, suffixed));
                _quoted[node] = suffixed || name != info.Target ? QuoteKey(name) : info.Quoted!;
            }
        }

        // Do two different input keys map to the same target? Small objects (the usual case) are checked pair by pair.
        private bool HasCollision(Span<Member> members)
        {
            if (members.Length <= 16)
            {
                for (var i = 1; i < members.Length; i++)
                {
                    for (var j = 0; j < i; j++)
                    {
                        if (members[i].Info.Target == members[j].Info.Target && members[i].Info.Key != members[j].Info.Key)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            _seen.Clear();
            foreach (var m in members)
            {
                if (_seen.TryGetValue(m.Info.Target, out var key) && key != m.Info.Key)
                {
                    return true;
                }

                _seen.TryAdd(m.Info.Target, m.Info.Key);
            }

            return false;
        }

        // The rare path: group colliding keys, name them by the rule and record the collisions.
        private Dictionary<string, (string Name, bool Suffixed)> Collide(Span<Member> members, string path)
        {
            // Group by target in first-appearance order; within a group, the distinct input keys in order.
            var order = new List<string>();
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in members)
            {
                taken.Add(m.Info.Target);
                if (!groups.TryGetValue(m.Info.Target, out var keys))
                {
                    groups[m.Info.Target] = keys = [];
                    order.Add(m.Info.Target);
                }

                if (!keys.Contains(m.Info.Key))
                {
                    keys.Add(m.Info.Key);
                }
            }

            var resolved = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
            foreach (var target in order)
            {
                var keys = groups[target];
                if (keys.Count < 2)
                {
                    continue;
                }

                var names = new string[keys.Count];
                var showIndex = -1;
                for (var k = 0; k < keys.Count; k++)
                {
                    string name;
                    var suffixed = false;
                    if (options.Collisions is CollisionRule.LeaveUnrenamed or CollisionRule.Fail)
                    {
                        name = keys[k];
                    }
                    else if (k == (options.Collisions == CollisionRule.KeepSecond ? 1 : 0))
                    {
                        name = target;
                    }
                    else
                    {
                        name = Suffix(target, taken);
                        suffixed = true;
                    }

                    names[k] = name;
                    resolved[keys[k]] = (name, suffixed);
                    if (showIndex < 0 && name != target)
                    {
                        showIndex = k;
                    }
                }

                var showKey = keys[Math.Max(showIndex, 0)];
                var showNode = -1;
                foreach (var m in members)
                {
                    if (m.Info.Key == showKey)
                    {
                        showNode = m.Node;
                        break;
                    }
                }

                _collisions.Add(new PendingCollision(path, [.. keys], target, names, showNode));
            }

            return resolved;
        }

        // user_id → user_id_2 (snake) or userId → userId2 (camel, Pascal), counting up until the name is free.
        private string Suffix(string target, HashSet<string> taken)
        {
            var separator = options.Case == KeyCase.Snake ? "_" : "";
            for (var n = 2; ; n++)
            {
                var name = string.Concat(target, separator, n.ToString(CultureInfo.InvariantCulture));
                if (taken.Add(name))
                {
                    return name;
                }
            }
        }

        // The decoded key, its target and the quoted target, from the raw key token. Big documents repeat the same
        // keys (an array of 100 000 users), so each distinct raw key is decoded and converted once.
        private KeyInfo Key(int node)
        {
            var n = tree.NodeAt(node);
            var raw = _text.AsSpan(n.KeyStart + 1, n.KeyEnd - n.KeyStart - 2);
            // DEV NOTE: an "alternate lookup" (.NET 9) finds a string key by a ReadOnlySpan<char> without first
            // allocating a string for it — Go's compiler does the same for m[string(b)] with a []byte b.
            if (_keysBySpan.TryGetValue(raw, out var info))
            {
                return info;
            }

            var key = JsonStrings.Decode(raw);
            var target = KeyCaseConverter.Convert(key, options.Case, options.Acronyms);
            info = new KeyInfo(key, target, target == key ? null : QuoteKey(target));
            _keys[raw.ToString()] = info;
            Classify(key);
            return info;
        }

        // Cheap style check for "input · mixed case": does this key rule out snake_case, camelCase, PascalCase?
        private void Classify(string key)
        {
            var i = 0;
            while (i < key.Length && key[i] is '_' or '$' or '@')
            {
                i++;
            }

            bool upper = false, separator = false, dashOrSpace = false;
            char? firstLetter = null;
            for (; i < key.Length; i++)
            {
                var c = key[i];
                if (c is '_' or '-' or '.' or ' ')
                {
                    separator = true;
                    dashOrSpace |= c != '_';
                }
                else if (char.IsLetter(c))
                {
                    firstLetter ??= c;
                    upper |= char.IsUpper(c);
                }
            }

            if (firstLetter is not { } first)
            {
                return;
            }

            _notSnake |= upper || dashOrSpace;
            _notCamel |= separator || char.IsUpper(first);
            _notPascal |= separator || !char.IsUpper(first);
        }

        private string DecodeKey(int node)
        {
            var n = tree.NodeAt(node);
            return JsonStrings.Decode(_text.AsSpan(n.KeyStart + 1, n.KeyEnd - n.KeyStart - 2));
        }

        // ---------- output ----------

        // The input with each renamed key token replaced. Node indexes follow the text (the parser adds a node when its
        // value starts, and a member's key comes right before its value), so one pass in index order meets the keys in
        // text order: no sort. Keys never contain a line break, so each key keeps its line; its column moves by what
        // the renames before it on the same line added or removed.
        private string Splice()
        {
            var sb = new StringBuilder(_text.Length + (_renames.Count * 4));
            _inputAt = new TextPosition[tree.NodeCount];
            _outputAt = new TextPosition[tree.NodeCount];
            int at = 0, shift = 0, line = 0, lineShift = 0;
            for (var i = 0; i < tree.NodeCount; i++)
            {
                var n = tree.NodeAt(i);
                if (n.KeyStart < 0)
                {
                    continue;
                }

                var pos = tree.PositionAt(n.KeyStart);
                if (pos.Line != line)
                {
                    (line, lineShift) = (pos.Line, shift);
                }

                _inputAt[i] = pos;
                _outputAt[i] = new TextPosition(pos.Line, pos.Column + shift - lineShift);
                if (_quoted[i] is { } quoted)
                {
                    sb.Append(_text, at, n.KeyStart - at).Append(quoted);
                    at = n.KeyEnd;
                    shift += quoted.Length - (n.KeyEnd - n.KeyStart);
                }
            }

            sb.Append(_text, at, _text.Length - at);
            return sb.ToString();
        }

        // Sort keys: the output was re-emitted by JsonFormatter. Walk input and output trees side by side (members are
        // matched by stable sort on the output name) to find where each input key ended up.
        private Func<int, TextPosition> SortedPositions(string output)
        {
            var outTree = JsonSource.Parse(output, JsonSourceOptions.Strict, ct).Tree!;
            var keyStarts = new int[tree.NodeCount];
            Walk(tree.Root.Index, outTree.Root.Index);
            return node => outTree.PositionAt(keyStarts[node]);

            void Walk(int inIndex, int outIndex)
            {
                var inNode = tree.NodeAt(inIndex);
                if (inNode.Kind is not (JsonNodeKind.Object or JsonNodeKind.Array))
                {
                    return;
                }

                var inChildren = new List<int>();
                for (var c = inNode.FirstChild; c >= 0; c = tree.NodeAt(c).NextSibling)
                {
                    inChildren.Add(c);
                }

                IEnumerable<int> ordered = inNode.Kind == JsonNodeKind.Object
                    ? inChildren.OrderBy(c => _finalNames[c] ?? DecodeKey(c), StringComparer.Ordinal)
                    : inChildren;
                var outChild = outTree.NodeAt(outIndex).FirstChild;
                foreach (var inChild in ordered)
                {
                    keyStarts[inChild] = outTree.NodeAt(outChild).KeyStart;
                    Walk(inChild, outChild);
                    outChild = outTree.NodeAt(outChild).NextSibling;
                }
            }
        }
    }
}
