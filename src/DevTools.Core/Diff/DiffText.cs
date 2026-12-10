namespace DevTools.Core.Diff;

/// <summary>
/// One side of a comparison split into lines the way Monaco counts them: a line ends at <c>\n</c>, <c>\r\n</c> or a
/// lone <c>\r</c>, and a text that ends with a line break has one more, empty, line after it. Lines are not copied:
/// each one is a start offset and two ends (without and with its line break) into <see cref="Text"/>.
/// </summary>
// DEV NOTE: the same "offsets into the original string" idea as the JSON Viewer's index — a Go `[]struct{start, end
// int}` over one string instead of a `[]string`. `Line(i)` hands out a ReadOnlySpan<char> (a Go sub-slice s[a:b]) that
// shares the text's memory, so splitting 5 MB allocates three int arrays and no strings.
public sealed class DiffText
{
    private readonly int[] _starts;
    private readonly int[] _contentEnds;
    private readonly int[] _ends;

    public DiffText(string text)
    {
        Text = text;
        var starts = new List<int>(Math.Max(16, text.Length / 32)) { 0 };
        var contentEnds = new List<int>(starts.Capacity);
        var ends = new List<int>(starts.Capacity);
        var span = text.AsSpan();
        var i = 0;
        while (true)
        {
            // DEV NOTE: IndexOfAny with two chars is vectorised (SIMD), like bytes.IndexAny in Go but much faster.
            var next = span[i..].IndexOfAny('\n', '\r');
            if (next < 0)
            {
                contentEnds.Add(text.Length);
                ends.Add(text.Length);
                break;
            }

            var at = i + next;
            var end = text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? at + 2 : at + 1;
            contentEnds.Add(at);
            ends.Add(end);
            starts.Add(end);
            i = end;
        }

        _starts = [.. starts];
        _contentEnds = [.. contentEnds];
        _ends = [.. ends];
    }

    public string Text { get; }

    /// <summary>Lines as an editor shows them: an empty text has one.</summary>
    public int Count => _starts.Length;

    /// <summary>Lines as a person counts them: a final line break does not start another line, and an empty text has none.</summary>
    public int DisplayCount => Text.Length == 0 ? 0 : HasFinalNewline ? Count - 1 : Count;

    /// <summary>The text ends with a line break (so its last editor line is empty).</summary>
    public bool HasFinalNewline => Text.Length > 0 && Text[^1] is '\n' or '\r';

    /// <summary>A line without its line break.</summary>
    public ReadOnlySpan<char> Line(int index) => Text.AsSpan(_starts[index], _contentEnds[index] - _starts[index]);

    /// <summary>A line with its line break, if it has one.</summary>
    public ReadOnlySpan<char> LineWithEnding(int index) => Text.AsSpan(_starts[index], _ends[index] - _starts[index]);

    /// <summary>"LF", "CRLF", "CR", "Mixed", or "—" when the text has no line break.</summary>
    public string LineEnding
    {
        get
        {
            string? found = null;
            for (var i = 0; i < Count - 1; i++)
            {
                var kind = (_ends[i] - _contentEnds[i]) == 2 ? "CRLF" : Text[_contentEnds[i]] == '\r' ? "CR" : "LF";
                if (found is null)
                {
                    found = kind;
                }
                else if (found != kind)
                {
                    return "Mixed";
                }
            }

            return found ?? "—";
        }
    }
}
