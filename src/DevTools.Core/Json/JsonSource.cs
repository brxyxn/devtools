using System.Buffers;
using System.Diagnostics;

namespace DevTools.Core.Json;

/// <summary>
/// A strict RFC 8259 parser that keeps track of where everything is. It stops at the first syntax error and
/// explains it in our own words, with the exact line and column, plus a hint when it recognises the mistake.
/// </summary>
/// <remarks>
/// Why not <c>Utf8JsonReader</c>, as the spec first suggested: its failures are English sentences with no error
/// code, so mapping them to our messages means parsing exception text; its positions are bytes, and differ by
/// case (sometimes the bad char, sometimes the end of the previous token). This parser works on the editor's
/// own UTF-16 text, so columns match Monaco with no conversion. Validity is cross-checked against
/// <c>JsonDocument</c> in the tests, and <c>JsonDocument</c> still parses the text for schema checks.
/// </remarks>
public static class JsonSource
{
    /// <summary>Parses <paramref name="text"/>. A leading byte order mark (U+FEFF) is skipped.</summary>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled.</exception>
    public static JsonParseResult Parse(string text, JsonSourceOptions? options = null, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var parser = new Parser(text, options ?? JsonSourceOptions.Strict, ct);
        try
        {
            return parser.Run() with { Elapsed = watch.Elapsed };
        }
        catch (SyntaxFailure failure)
        {
            return new JsonParseResult(null, failure.Error, watch.Elapsed);
        }
    }

    /// <summary>Thrown inside the parser to unwind to <see cref="Parse"/>; never leaves this class.</summary>
    // DEV NOTE: an exception used as a private "goto out" — the parser is recursive, and unwinding through every
    // level with error checks would bury the grammar. Go code would return err from each function instead.
    private sealed class SyntaxFailure(JsonSyntaxError error) : Exception(error.Message)
    {
        public JsonSyntaxError Error { get; } = error;
    }

    private sealed class Parser(string text, JsonSourceOptions options, CancellationToken ct)
    {
        // DEV NOTE: SearchValues precomputes a vectorised lookup (SIMD) for IndexOfAny — the string scan then runs
        // many chars per CPU instruction. This is what keeps a 10 MB parse well under the 150 ms budget.
        private static readonly SearchValues<char> _stringStops =
            SearchValues.Create("\"\\" + new string(Enumerable.Range(0, 0x20).Select(i => (char)i).ToArray()));

        private readonly List<JsonSourceTree.Node>? _nodes = options.BuildTree ? [] : null;
        private int _pos;
        private int _keys, _arrays, _items, _values, _maxDepth, _ticks;

        public JsonParseResult Run()
        {
            if (_pos < text.Length && text[0] == (char)0xFEFF) // byte order mark
            {
                _pos = 1;
            }

            SkipWhitespace();
            if (_pos >= text.Length)
            {
                return new JsonParseResult(null, null, TimeSpan.Zero);
            }

            Value(0, -1, -1);
            SkipWhitespace();
            if (_pos < text.Length)
            {
                Fail(_pos, "extra-content", "Unexpected content after the root value",
                    "A JSON document has one root value. Wrap several values in an array: [ … , … ].", WordLength(_pos));
            }

            var tree = _nodes is null ? null : new JsonSourceTree(text, _nodes, _maxDepth);
            return new JsonParseResult(tree, null, TimeSpan.Zero)
            {
                Counts = new JsonCounts(_keys, _maxDepth, _arrays, _items, _values),
            };
        }

        // ---------- values ----------

        // Parses one value at _pos (whitespace already skipped). Returns its node index (-1 without a tree).
        private int Value(int depth, int keyStart, int keyEnd)
        {
            if (_pos >= text.Length)
            {
                UnexpectedEnd("a value");
            }

            if ((++_ticks & 0x3FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            _values++;
            var start = _pos;
            var c = text[_pos];
            switch (c)
            {
                case '{':
                    return Object(depth + 1, keyStart, keyEnd);
                case '[':
                    return Array(depth + 1, keyStart, keyEnd);
                case '"':
                    String();
                    return Add(JsonNodeKind.String, start, keyStart, keyEnd);
                case '-' or (>= '0' and <= '9'):
                    Number();
                    return Add(JsonNodeKind.Number, start, keyStart, keyEnd);
                case 't' or 'f' or 'n':
                    return Add(Literal(), start, keyStart, keyEnd);
                default:
                    UnexpectedValueStart(_pos);
                    return -1; // not reached
            }
        }

        private int Object(int depth, int keyStart, int keyEnd)
        {
            var open = _pos;
            CheckDepth(depth);
            var node = Add(JsonNodeKind.Object, open, keyStart, keyEnd);
            _pos++;
            SkipWhitespace();
            if (_pos < text.Length && text[_pos] == '}')
            {
                _pos++;
                Close(node);
                return node;
            }

            var lastChild = -1;
            var afterComma = false;
            int commaAt = -1, prevStart = -1, prevEnd = -1;
            while (true)
            {
                if (_pos >= text.Length)
                {
                    UnexpectedEnd(afterComma ? "a property name" : "a property name or '}'", open);
                }

                var c = text[_pos];
                if (c != '"')
                {
                    if (c == '}' && afterComma)
                    {
                        if (options.AllowTrailingCommas)
                        {
                            _pos++;
                            break;
                        }

                        Fail(_pos, "trailing-comma", "Expected a property name after ','", TrailingCommaHint(prevStart, prevEnd, commaAt));
                    }

                    var hint = c == '\'' ? "Strings must use double quotes."
                        : char.IsLetter(c) || c is '_' or '$' ? "Property names must be in double quotes: \"name\"."
                        : null;
                    Fail(_pos, "expected-property-name",
                        afterComma ? "Expected a property name after ','" : "Expected a property name or '}' after '{'", hint, WordLength(_pos));
                }

                var nameStart = _pos;
                String();
                var nameEnd = _pos;
                _keys++;
                SkipWhitespace();
                if (_pos >= text.Length)
                {
                    UnexpectedEnd("':'", open);
                }

                if (text[_pos] != ':')
                {
                    Fail(_pos, "expected-colon", "Expected ':' after property name", null, WordLength(_pos));
                }

                _pos++;
                SkipWhitespace();
                prevStart = _pos;
                var child = Value(depth, nameStart, nameEnd);
                prevEnd = _pos;
                lastChild = Link(node, lastChild, child);
                SkipWhitespace();
                if (_pos >= text.Length)
                {
                    UnexpectedEnd("',' or '}'", open);
                }

                c = text[_pos];
                if (c == ',')
                {
                    commaAt = _pos++;
                    afterComma = true;
                    SkipWhitespace();
                    continue;
                }

                if (c == '}')
                {
                    _pos++;
                    break;
                }

                Fail(_pos, "expected-comma-or-brace", "Expected ',' or '}' after property value",
                    StartsValue(c) ? MissingCommaHint(prevStart, prevEnd, _pos) : null, WordLength(_pos));
            }

            Close(node);
            return node;
        }

        private int Array(int depth, int keyStart, int keyEnd)
        {
            var open = _pos;
            CheckDepth(depth);
            _arrays++;
            var node = Add(JsonNodeKind.Array, open, keyStart, keyEnd);
            _pos++;
            SkipWhitespace();
            if (_pos < text.Length && text[_pos] == ']')
            {
                _pos++;
                Close(node);
                return node;
            }

            var lastChild = -1;
            var afterComma = false;
            int commaAt = -1, prevStart = -1, prevEnd = -1;
            while (true)
            {
                if (_pos >= text.Length)
                {
                    UnexpectedEnd("a value", open);
                }

                if (afterComma && text[_pos] == ']')
                {
                    if (options.AllowTrailingCommas)
                    {
                        _pos++;
                        break;
                    }

                    Fail(_pos, "trailing-comma", "Unexpected ']'. Expected '{', '[' or a value", TrailingCommaHint(prevStart, prevEnd, commaAt));
                }

                prevStart = _pos;
                var child = Value(depth, -1, -1);
                prevEnd = _pos;
                _items++;
                lastChild = Link(node, lastChild, child);
                SkipWhitespace();
                if (_pos >= text.Length)
                {
                    UnexpectedEnd("',' or ']'", open);
                }

                var c = text[_pos];
                if (c == ',')
                {
                    commaAt = _pos++;
                    afterComma = true;
                    SkipWhitespace();
                    continue;
                }

                if (c == ']')
                {
                    _pos++;
                    break;
                }

                Fail(_pos, "expected-comma-or-bracket", "Expected ',' or ']' after array item",
                    StartsValue(c) ? MissingCommaHint(prevStart, prevEnd, _pos) : null, WordLength(_pos));
            }

            Close(node);
            return node;
        }

        private void String()
        {
            var start = _pos++;
            while (true)
            {
                var next = text.AsSpan(_pos).IndexOfAny(_stringStops);
                if (next < 0)
                {
                    Fail(start, "unterminated-string", "Unterminated string", "The closing \" is missing.", 1);
                }

                _pos += next;
                var c = text[_pos];
                if (c == '"')
                {
                    _pos++;
                    return;
                }

                if (c == '\\')
                {
                    Escape(start);
                    continue;
                }

                if (c is '\n' or '\r')
                {
                    Fail(start, "unterminated-string", "Unterminated string",
                        "The string runs to the end of the line without a closing \". Write a line break inside a string as \\n.", 1);
                }

                Fail(_pos, "control-character", $"Unescaped control character {CharName(c)} in string",
                    c == '\t' ? "Write a tab inside a string as \\t." : "Control characters must be escaped, e.g. \\u0001.");
            }
        }

        private void Escape(int stringStart)
        {
            if (_pos + 1 >= text.Length)
            {
                Fail(stringStart, "unterminated-string", "Unterminated string", "The closing \" is missing.", 1);
            }

            var e = text[_pos + 1];
            if (e is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't')
            {
                _pos += 2;
                return;
            }

            if (e == 'u')
            {
                var hex = 0;
                while (hex < 4 && _pos + 2 + hex < text.Length && char.IsAsciiHexDigit(text[_pos + 2 + hex]))
                {
                    hex++;
                }

                if (hex == 4)
                {
                    _pos += 6;
                    return;
                }

                var shown = text.Substring(_pos, Math.Min(6, text.Length - _pos));
                Fail(_pos, "invalid-escape", $"Invalid escape sequence '{shown}'", "\\u needs exactly four hex digits, e.g. \\u00e9.", 2 + hex);
            }

            Fail(_pos, "invalid-escape", $"Invalid escape sequence '\\{e}'",
                "Valid escapes are \\\" \\\\ \\/ \\b \\f \\n \\r \\t and \\uXXXX.", 2);
        }

        private void Number()
        {
            var start = _pos;
            if (text[_pos] == '-')
            {
                _pos++;
            }

            if (_pos < text.Length && text[_pos] == '0')
            {
                _pos++;
                if (_pos < text.Length && char.IsAsciiDigit(text[_pos]))
                {
                    BadNumber(start, "Numbers cannot start with 0 unless they are 0 (or 0.5 etc.).");
                }
            }
            else if (_pos < text.Length && text[_pos] is >= '1' and <= '9')
            {
                Digits();
            }
            else
            {
                if (_pos < text.Length && text[_pos] == 'I')
                {
                    UnexpectedValueStart(start);
                }

                BadNumber(start, "A '-' must be followed by a digit.");
            }

            if (_pos < text.Length && text[_pos] == '.')
            {
                _pos++;
                if (_pos >= text.Length || !char.IsAsciiDigit(text[_pos]))
                {
                    BadNumber(start, "A decimal point must be followed by a digit: 1.0, not 1.");
                }

                Digits();
            }

            if (_pos < text.Length && text[_pos] is 'e' or 'E')
            {
                _pos++;
                if (_pos < text.Length && text[_pos] is '+' or '-')
                {
                    _pos++;
                }

                if (_pos >= text.Length || !char.IsAsciiDigit(text[_pos]))
                {
                    BadNumber(start, "An exponent needs digits: 1e5, 1.5E-3.");
                }

                Digits();
            }
        }

        private void Digits()
        {
            while (_pos < text.Length && char.IsAsciiDigit(text[_pos]))
            {
                _pos++;
            }
        }

        private void BadNumber(int start, string hint)
        {
            var end = start;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '.' or '+' or '-'))
            {
                end++;
            }

            Fail(start, "invalid-number", $"Invalid number '{Clip(text[start..end])}'", hint, Math.Max(1, end - start));
        }

        private JsonNodeKind Literal()
        {
            var start = _pos;
            foreach (var (word, kind) in _literals)
            {
                if (text.AsSpan(_pos).StartsWith(word, StringComparison.Ordinal) && !IsWordChar(_pos + word.Length))
                {
                    _pos += word.Length;
                    return kind;
                }
            }

            var length = WordLength(start);
            var typed = text.Substring(start, length);
            var guess = _literals.Select(l => l.Word).FirstOrDefault(w => w[0] == typed[0]);
            Fail(start, "invalid-literal", $"Invalid value '{Clip(typed)}'",
                guess is null ? null : $"Did you mean {guess}? Literals are lower case: true, false, null.", length);
            return default; // not reached
        }

        private static readonly (string Word, JsonNodeKind Kind)[] _literals =
            [("true", JsonNodeKind.True), ("false", JsonNodeKind.False), ("null", JsonNodeKind.Null)];

        // ---------- errors ----------

        private void UnexpectedValueStart(int at)
        {
            var c = text[at];
            var word = text.Substring(at, WordLength(at));
            var hint = c switch
            {
                '\'' => "Strings must use double quotes.",
                _ when word is "NaN" or "Infinity" or "-Infinity" or "undefined" => "NaN, Infinity and undefined are not JSON values. Use null or a string.",
                _ when word is "True" or "False" or "None" or "Null" or "TRUE" or "FALSE" or "NULL" => "Literals are lower case: true, false, null.",
                _ => null,
            };
            Fail(at, "unexpected-character", $"Unexpected '{CharName(c)}'. Expected '{{', '[' or a value", hint, word.Length > 0 ? word.Length : 1);
        }

        private void UnexpectedEnd(string expected, int openedAt = -1)
        {
            string? hint = null;
            if (openedAt >= 0)
            {
                var at = TextLines.PositionAt(text, openedAt);
                hint = $"'{text[openedAt]}' opened at line {at.Line}, column {at.Column} is never closed.";
            }

            Fail(text.Length, "unexpected-end", $"Unexpected end of input. Expected {expected}", hint);
        }

        private string MissingCommaHint(int prevStart, int prevEnd, int errorAt)
        {
            var token = TokenLabel(prevStart, prevEnd);
            var prevLine = TextLines.PositionAt(text, prevEnd).Line;
            var errorLine = TextLines.PositionAt(text, errorAt).Line;
            return prevLine < errorLine
                ? $"Line {prevLine} ends without a comma after {token}."
                : $"A comma is missing after {token}.";
        }

        private string TrailingCommaHint(int prevStart, int prevEnd, int commaAt) =>
            $"Trailing comma after {TokenLabel(prevStart, prevEnd)} on line {TextLines.PositionAt(text, commaAt).Line}.";

        // How a value is named in a hint: scalars as typed ("EUR", 214.5), containers by their closing bracket.
        private string TokenLabel(int start, int end) =>
            text[start] is '{' or '[' ? $"'{text[end - 1]}'" : Clip(text[start..end]);

        // Every failure goes through here. A comment where something else was expected gets its own message,
        // because "Expected ','" would hide the real problem.
        private void Fail(int at, string code, string message, string? hint, int length = 1)
        {
            if (!options.AllowComments && at + 1 < text.Length && text[at] == '/' && text[at + 1] is '/' or '*')
            {
                (code, message, length) = ("comment", "Comments are not allowed in JSON", text[at + 1] == '/' ? LineRest(at) : 2);
                hint = "JSON has no comments. For JSONC, use the JSON Minifier's \"Strip comments\" action.";
            }

            var pos = TextLines.PositionAt(text, at);
            var lineRest = LineRest(at);
            throw new SyntaxFailure(new JsonSyntaxError(pos, code, message, hint, Math.Max(1, Math.Min(length, lineRest))));
        }

        // ---------- helpers ----------

        private void SkipWhitespace()
        {
            while (_pos < text.Length)
            {
                var c = text[_pos];
                if (c is ' ' or '\t' or '\n' or '\r')
                {
                    _pos++;
                }
                else if (options.AllowComments && c == '/' && _pos + 1 < text.Length && text[_pos + 1] is '/' or '*')
                {
                    SkipComment();
                }
                else
                {
                    return;
                }
            }
        }

        private void SkipComment()
        {
            if (text[_pos + 1] == '/')
            {
                var end = text.AsSpan(_pos).IndexOfAny('\n', '\r');
                _pos = end < 0 ? text.Length : _pos + end;
                return;
            }

            var close = text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                Fail(_pos, "unterminated-comment", "Unterminated comment", "The closing */ is missing.", 2);
            }

            _pos = close + 2;
        }

        private void CheckDepth(int depth)
        {
            if (depth > options.MaxDepth)
            {
                Fail(_pos, "max-depth", $"Nesting is deeper than {options.MaxDepth} levels", null);
            }

            _maxDepth = Math.Max(_maxDepth, depth);
        }

        private int Add(JsonNodeKind kind, int start, int keyStart, int keyEnd)
        {
            if (_nodes is null)
            {
                return -1;
            }

            _nodes.Add(new JsonSourceTree.Node
            {
                Kind = kind,
                Start = start,
                End = _pos,
                KeyStart = keyStart,
                KeyEnd = keyEnd,
                FirstChild = -1,
                NextSibling = -1,
            });
            return _nodes.Count - 1;
        }

        // Containers get their end offset once the closing bracket is read.
        private void Close(int node)
        {
            if (_nodes is not null)
            {
                // DEV NOTE: List<T> of structs returns copies; CollectionsMarshal.AsSpan gives a ref into the backing
                // array so the field can be changed in place (Go's `&nodes[i]`).
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_nodes)[node].End = _pos;
            }
        }

        private int Link(int parent, int lastChild, int child)
        {
            if (_nodes is null)
            {
                return -1;
            }

            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_nodes);
            if (lastChild < 0)
            {
                span[parent].FirstChild = child;
            }
            else
            {
                span[lastChild].NextSibling = child;
            }

            return child;
        }

        private static bool StartsValue(char c) => c is '"' or '{' or '[' or '-' or (>= '0' and <= '9') or 't' or 'f' or 'n';

        private bool IsWordChar(int i) => i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');

        // Length of the "word" at i (letters, digits, _, -, .), at least 1; a quoted string counts to its closing quote.
        private int WordLength(int i)
        {
            if (i >= text.Length)
            {
                return 1;
            }

            if (text[i] == '"')
            {
                var close = text.IndexOfAny(['"', '\n', '\r'], i + 1);
                return close < 0 || text[close] != '"' ? 1 : close - i + 1;
            }

            var end = i;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-' or '.'))
            {
                end++;
            }

            return Math.Max(1, end - i);
        }

        private int LineRest(int at)
        {
            var end = text.AsSpan(at).IndexOfAny('\n', '\r');
            return end < 0 ? Math.Max(1, text.Length - at) : Math.Max(1, end);
        }

        private static string CharName(char c) => c < 0x20 || c == 0x7F ? $"U+{(int)c:X4}" : c.ToString();

        private static string Clip(string s) => s.Length <= 24 ? s : s[..23] + "…";
    }
}
