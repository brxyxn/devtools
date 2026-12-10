using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace DevTools.Core.Json;

/// <summary>How a text is indented, as shown in the editor foot ("2 spaces", "Tabs").</summary>
public sealed record JsonIndent(string Unit)
{
    public static readonly JsonIndent TwoSpaces = new("  ");

    public string Label => Unit == "\t" ? "Tabs" : Unit.Length == 1 ? "1 space" : $"{Unit.Length} spaces";
}

/// <summary>
/// The shared "preserving writer": minifies or re-indents valid JSON by moving only whitespace. Strings, numbers and
/// literals are copied char for char from the input, so <c>89.0</c>, <c>1e5</c>, <c>"\n"</c> and <c>"ü"</c> come
/// out exactly as they went in (serialising through a DOM would print <c>89</c> and might re-escape strings).
/// Used by the Validator's Format, the Minifier, and later the Normalizer and Viewer.
/// </summary>
/// <remarks>
/// Why chars and not <c>Utf8JsonReader</c> + <c>ArrayBufferWriter&lt;byte&gt;</c>, as the v1.2.0 spec first suggested:
/// the editor text is already a UTF-16 string, and errors must come from the shared <see cref="JsonSource"/> parser
/// (same messages and positions as the Validator). Copying slices of that string is byte-for-byte in the same sense —
/// nothing is decoded or re-encoded — without a UTF-8 round trip of a 10 MB input. Go's <c>json.Compact</c> and
/// <c>json.Indent</c> work the same way, on raw bytes.
/// </remarks>
public static class JsonFormatter
{
    // DEV NOTE: SearchValues precomputes a SIMD lookup, so IndexOfAnyExcept checks many chars per instruction.
    private static readonly SearchValues<char> _whitespace = SearchValues.Create(" \t\n\r");

    /// <summary>
    /// Re-indents <paramref name="text"/>, which must be valid JSON (check with <see cref="JsonSource.Parse"/>).
    /// Empty containers stay <c>{}</c> / <c>[]</c>. A leading byte order mark is dropped.
    /// </summary>
    /// <param name="text">Valid JSON.</param>
    /// <param name="indent">Indent unit; 2 spaces when null.</param>
    /// <param name="newLine">Line ending to write; pass the one the input uses (see <see cref="DetectNewLine"/>).</param>
    public static string Format(string text, JsonIndent? indent = null, string newLine = "\n") =>
        Write(text, (indent ?? JsonIndent.TwoSpaces).Unit, newLine, jsonc: false, CancellationToken.None);

    /// <summary>
    /// Checks <paramref name="text"/> with the shared parser, then minifies or pretty-prints it (LF line endings, no
    /// trailing newline, <c>"key": value</c> with one space). Invalid input gives the first syntax error instead, plus
    /// a <see cref="JsoncReport"/> when the text is valid JSONC; with <see cref="JsonFormatOptions.StripJsonc"/> such
    /// input is formatted with its comments and trailing commas left out.
    /// </summary>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled.</exception>
    public static JsonFormatResult Format(string text, JsonFormatOptions options, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var parse = JsonSource.Parse(text, JsonSourceOptions.Strict with { BuildTree = options.SortKeys }, ct);
        if (parse.IsEmpty)
        {
            return JsonFormatResult.Empty with { Elapsed = watch.Elapsed };
        }

        JsoncReport? jsonc = null;
        var lenient = false;
        if (parse.Error is { } error)
        {
            var loose = JsonSource.Parse(text, new JsonSourceOptions(AllowComments: true, AllowTrailingCommas: true, BuildTree: options.SortKeys), ct);
            if (!loose.IsValid)
            {
                // Not JSONC either. Once comments are being stripped, the error that matters is the one after them.
                return new JsonFormatResult(null, null, options.StripJsonc ? loose.Error : error, null, watch.Elapsed);
            }

            jsonc = CountJsonc(text);
            if (!options.StripJsonc)
            {
                return new JsonFormatResult(null, null, error, jsonc, watch.Elapsed);
            }

            (parse, lenient) = (loose, true);
        }

        var unit = options.Layout == JsonLayout.Pretty ? options.IndentUnit : null;
        var output = options.SortKeys
            ? new SortedWriter(parse.Tree!, unit, ct).Run()
            : Write(text, unit, "\n", lenient, ct);
        var sizes = new SizeStats(Encoding.UTF8.GetByteCount(text), Encoding.UTF8.GetByteCount(output), CountLines(text), CountLines(output));
        return new JsonFormatResult(output, sizes, null, jsonc, watch.Elapsed);
    }

    /// <summary>
    /// The name to save output under: the input's base name plus <c>.min.json</c> or <c>.pretty.json</c>.
    /// <c>a.json</c> → <c>a.min.json</c>; <c>a.min.json</c> stays <c>a.min.json</c> (never <c>a.min.min.json</c>).
    /// </summary>
    public static string OutputFileName(string inputFileName, JsonLayout layout)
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

        foreach (var suffix in (string[])[".min", ".pretty"])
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

        return name + (layout == JsonLayout.Minify ? ".min.json" : ".pretty.json");
    }

    /// <summary>
    /// Lines as an editor counts them: an empty text has one; <c>\n</c>, <c>\r\n</c> and a lone <c>\r</c> each end one.
    /// Same rule as <see cref="TextLines.Count"/>, without building the line table.
    /// </summary>
    public static int CountLines(string text)
    {
        var span = text.AsSpan();
        // DEV NOTE: MemoryExtensions.Count is vectorised (SIMD), like strings.Count in Go — fast on 10 MB.
        var lines = span.Count('\n') + 1;
        if (span.Contains('\r'))
        {
            for (var i = 0; i < span.Length; i++)
            {
                if (span[i] == '\r' && (i + 1 >= span.Length || span[i + 1] != '\n'))
                {
                    lines++;
                }
            }
        }

        return lines;
    }

    /// <summary>
    /// Counts the comments and trailing commas in a text that parses as JSONC (check that first; on other text the
    /// counts mean little).
    /// </summary>
    public static JsoncReport CountJsonc(string text)
    {
        int comments = 0, commas = 0;
        var i = 0;
        while (true)
        {
            i = SkipTrivia(text, i, jsonc: true, ref comments);
            if (i >= text.Length)
            {
                break;
            }

            switch (text[i])
            {
                case '"':
                    i = StringEnd(text, i);
                    break;
                case ',':
                    i = SkipTrivia(text, i + 1, jsonc: true, ref comments);
                    if (i < text.Length && text[i] is '}' or ']')
                    {
                        commas++;
                    }

                    break;
                default:
                    i++;
                    break;
            }
        }

        return new JsoncReport(comments, commas);
    }

    /// <summary>
    /// The indent the text already uses: the leading whitespace of the first indented line (tabs → Tabs).
    /// Minified or unindented text gets the default, 2 spaces.
    /// </summary>
    public static JsonIndent DetectIndent(string text)
    {
        // Look at the first 200 lines only, without copying the text (it may be 10 MB of one line).
        var rest = text.AsSpan();
        for (var n = 0; n < 200; n++)
        {
            var newline = rest.IndexOf('\n');
            if (newline < 0)
            {
                break;
            }

            rest = rest[(newline + 1)..];
            var end = rest.IndexOf('\n');
            var line = end < 0 ? rest : rest[..end];
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '\t')
            {
                return new JsonIndent("\t");
            }

            var spaces = 0;
            while (spaces < line.Length && line[spaces] == ' ')
            {
                spaces++;
            }

            if (spaces > 0 && spaces < line.Length && line[spaces] is not '\r')
            {
                return new JsonIndent(new string(' ', Math.Min(spaces, 8)));
            }
        }

        return JsonIndent.TwoSpaces;
    }

    /// <summary>"\r\n" when the first line break is CRLF, else "\n".</summary>
    public static string DetectNewLine(string text)
    {
        var i = text.IndexOf('\n');
        return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
    }

    // ---------- streaming writer (input order) ----------

    // One pass over valid text: whitespace (and, for JSONC, comments and trailing commas) is dropped, the indent is
    // written by us, and every string, number and literal is copied as a slice. A null unit minifies.
    private static string Write(string text, string? unit, string newLine, bool jsonc, CancellationToken ct)
    {
        var sb = new StringBuilder(unit is null ? text.Length : text.Length + (text.Length / 4));
        var colon = unit is null ? ":" : ": ";
        int depth = 0, ignored = 0, ticks = 0;
        var i = text.Length > 0 && text[0] == (char)0xFEFF ? 1 : 0;
        while (true)
        {
            i = SkipTrivia(text, i, jsonc, ref ignored);
            if (i >= text.Length)
            {
                break;
            }

            if ((++ticks & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var c = text[i];
            switch (c)
            {
                case '{' or '[':
                    var close = c == '{' ? '}' : ']';
                    var next = SkipTrivia(text, i + 1, jsonc, ref ignored);
                    if (next < text.Length && text[next] == close)
                    {
                        sb.Append(c).Append(close);
                        i = next + 1;
                        break;
                    }

                    sb.Append(c);
                    depth++;
                    NewLine(sb, unit, newLine, depth);
                    i++;
                    break;
                case '}' or ']':
                    depth--;
                    NewLine(sb, unit, newLine, depth);
                    sb.Append(c);
                    i++;
                    break;
                case ',':
                    i++;
                    if (jsonc)
                    {
                        var after = SkipTrivia(text, i, jsonc, ref ignored);
                        if (after < text.Length && text[after] is '}' or ']')
                        {
                            i = after; // a trailing comma: leave it out
                            break;
                        }
                    }

                    sb.Append(',');
                    NewLine(sb, unit, newLine, depth);
                    break;
                case ':':
                    sb.Append(colon);
                    i++;
                    break;
                case '"':
                    var end = StringEnd(text, i);
                    sb.Append(text, i, end - i);
                    i = end;
                    break;
                default:
                    // Number or literal: copy up to the next structural char, whitespace or comment.
                    var start = i;
                    while (i < text.Length && text[i] is not (',' or '}' or ']' or ':' or ' ' or '\t' or '\n' or '\r' or '/'))
                    {
                        i++;
                    }

                    sb.Append(text, start, i - start);
                    break;
            }
        }

        return sb.ToString();
    }

    // ---------- sorted writer (from the source tree) ----------

    // Walks the parsed tree, sorting object members by decoded key. Keys and values are still written as raw slices of
    // the source, so "b" sorts as "b" but is written as "b".
    private sealed class SortedWriter(JsonSourceTree tree, string? unit, CancellationToken ct)
    {
        private readonly string _text = tree.Text;
        private readonly StringBuilder _sb = new(tree.Text.Length);
        private int _ticks;

        public string Run()
        {
            if (!tree.Root.IsNone)
            {
                Value(tree.Root.Index, 0);
            }

            return _sb.ToString();
        }

        private void Value(int index, int depth)
        {
            if ((++_ticks & 0x3FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var node = tree.NodeAt(index);
            switch (node.Kind)
            {
                case JsonNodeKind.Object:
                    Container(node, depth, '{', '}', sort: true);
                    break;
                case JsonNodeKind.Array:
                    Container(node, depth, '[', ']', sort: false);
                    break;
                default:
                    _sb.Append(_text, node.Start, node.End - node.Start);
                    break;
            }
        }

        private void Container(JsonSourceTree.Node node, int depth, char open, char close, bool sort)
        {
            if (node.FirstChild < 0)
            {
                _sb.Append(open).Append(close);
                return;
            }

            var children = new List<int>();
            for (var child = node.FirstChild; child >= 0; child = tree.NodeAt(child).NextSibling)
            {
                children.Add(child);
            }

            // DEV NOTE: LINQ's OrderBy is a stable sort (equal keys keep their order), unlike List<T>.Sort — the
            // same difference as Go's sort.SliceStable vs sort.Slice. Duplicate keys must stay in input order.
            IEnumerable<int> ordered = sort ? children.OrderBy(Key, StringComparer.Ordinal) : children;

            _sb.Append(open);
            var first = true;
            foreach (var child in ordered)
            {
                if (!first)
                {
                    _sb.Append(',');
                }

                first = false;
                NewLine(_sb, unit, "\n", depth + 1);
                if (sort)
                {
                    var member = tree.NodeAt(child);
                    _sb.Append(_text, member.KeyStart, member.KeyEnd - member.KeyStart).Append(unit is null ? ":" : ": ");
                }

                Value(child, depth + 1);
            }

            NewLine(_sb, unit, "\n", depth);
            _sb.Append(close);
        }

        private string Key(int index)
        {
            var member = tree.NodeAt(index);
            return JsonStrings.Decode(_text.AsSpan(member.KeyStart + 1, member.KeyEnd - member.KeyStart - 2));
        }
    }

    // ---------- helpers ----------

    private static void NewLine(StringBuilder sb, string? unit, string newLine, int depth)
    {
        if (unit is null)
        {
            return;
        }

        sb.Append(newLine);
        for (var d = 0; d < depth; d++)
        {
            sb.Append(unit);
        }
    }

    // Offset of the next char that is not whitespace or, for JSONC, part of a comment. Counts the comments passed.
    private static int SkipTrivia(string text, int i, bool jsonc, ref int comments)
    {
        while (i < text.Length)
        {
            var c = text[i];
            if (c is ' ' or '\t' or '\n' or '\r')
            {
                // Indentation comes in runs (a newline, then many spaces): skip the run in one vectorised search.
                var run = text.AsSpan(i + 1).IndexOfAnyExcept(_whitespace);
                i = run < 0 ? text.Length : i + 1 + run;
            }
            else if (jsonc && c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.AsSpan(i).IndexOfAny('\n', '\r');
                i = end < 0 ? text.Length : i + end;
                comments++;
            }
            else if (jsonc && c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
                comments++;
            }
            else
            {
                return i;
            }
        }

        return i;
    }

    // Offset after the closing quote of the string starting at `start`.
    private static int StringEnd(string text, int start)
    {
        var i = start + 1;
        while (i < text.Length)
        {
            var next = text.AsSpan(i).IndexOfAny('"', '\\');
            if (next < 0)
            {
                return text.Length;
            }

            i += next;
            if (text[i] == '\\')
            {
                i += 2;
            }
            else
            {
                return i + 1;
            }
        }

        return text.Length;
    }
}
