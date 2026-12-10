using System.Text;

namespace DevTools.Core.Diff;

/// <summary>
/// Writes a diff as a unified patch (<c>diff -u</c> / <c>git diff</c> format) that <c>git apply</c> and <c>patch</c>
/// accept. Build the <see cref="DiffResult"/> with <see cref="DiffOptions.Exact"/>: with ignore options the patch still
/// applies, but applying it does not give exactly the right side.
/// </summary>
public static class UnifiedPatch
{
    private const string NoNewline = "\\ No newline at end of file";

    /// <param name="r">The diff.</param>
    /// <param name="leftName">File name after <c>--- a/</c>.</param>
    /// <param name="rightName">File name after <c>+++ b/</c>.</param>
    /// <param name="context">Unchanged lines around each change.</param>
    /// <returns>The patch, or an empty string when the sides are the same.</returns>
    public static string Format(DiffResult r, string leftName, string rightName, int context = 3)
    {
        var ops = Operations(r);
        if (!ops.Any(op => op.Kind != ' '))
        {
            return "";
        }

        var sb = new StringBuilder();
        sb.Append("--- a/").Append(leftName).Append('\n');
        sb.Append("+++ b/").Append(rightName).Append('\n');

        var i = 0;
        while (i < ops.Count)
        {
            // Next change, then grow the hunk while the following change is within 2 × context unchanged lines.
            var first = ops.FindIndex(i, op => op.Kind != ' ');
            if (first < 0)
            {
                break;
            }

            var start = Math.Max(i, first - context);
            var end = first;
            while (true)
            {
                var last = end;
                while (last < ops.Count && ops[last].Kind != ' ')
                {
                    last++;
                }

                var next = ops.FindIndex(last, op => op.Kind != ' ');
                if (next >= 0 && next - last <= 2 * context)
                {
                    end = next;
                    continue;
                }

                end = Math.Min(ops.Count, last + context);
                break;
            }

            WriteHunk(sb, r, ops, start, end);
            i = end;
        }

        return sb.ToString();
    }

    private static void WriteHunk(StringBuilder sb, DiffResult r, List<Op> ops, int start, int end)
    {
        var hunk = ops.GetRange(start, end - start);
        var oldCount = hunk.Count(op => op.Kind != '+');
        var newCount = hunk.Count(op => op.Kind != '-');
        // A hunk with no lines on one side names the line before it (0 at the very start), as diff -u does.
        var oldStart = hunk.FirstOrDefault(op => op.Kind != '+')?.Left + 1 ?? LineBefore(ops, start, left: true);
        var newStart = hunk.FirstOrDefault(op => op.Kind != '-')?.Right + 1 ?? LineBefore(ops, start, left: false);
        sb.Append("@@ -").Append(Range(oldStart, oldCount)).Append(" +").Append(Range(newStart, newCount)).Append(" @@\n");

        foreach (var op in hunk)
        {
            var (text, index) = op.Kind == '+' ? (r.Right, op.Right) : (r.Left, op.Left);
            var line = text.LineWithEnding(index);
            sb.Append(op.Kind).Append(line);
            if (line.Length == 0 || line[^1] is not ('\n' or '\r'))
            {
                sb.Append('\n').Append(NoNewline).Append('\n');
            }
        }
    }

    private static int LineBefore(List<Op> ops, int index, bool left)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (left ? ops[i].Kind != '+' : ops[i].Kind != '-')
            {
                return (left ? ops[i].Left : ops[i].Right) + 1;
            }
        }

        return 0;
    }

    private static string Range(int start, int count) => count == 1 ? $"{start}" : $"{start},{count}";

    /// <summary>One patch line: ' ' unchanged, '-' left only, '+' right only, with 0-based line indexes.</summary>
    private sealed record Op(char Kind, int Left, int Right);

    // The diff as a list of unchanged / removed / added lines. Lines count as files do: the empty "line" after a final
    // line break is not a line, so it never appears in a patch.
    private static List<Op> Operations(DiffResult r)
    {
        var (leftLines, rightLines) = (FileLines(r.Left), FileLines(r.Right));
        var ops = new List<Op>(Math.Max(leftLines, rightLines));
        var (x, y) = (0, 0);
        foreach (var block in r.Blocks)
        {
            Same(block.LeftStart, block.RightStart);
            // Removed lines first, then added ones: a modified line becomes a '-' and a '+'.
            foreach (var row in block.Rows.Where(row => row.Left >= 0 && row.Left < leftLines))
            {
                ops.Add(new Op('-', row.Left, -1));
            }

            foreach (var row in block.Rows.Where(row => row.Right >= 0 && row.Right < rightLines))
            {
                ops.Add(new Op('+', -1, row.Right));
            }

            (x, y) = (block.LeftStart + block.LeftCount, block.RightStart + block.RightCount);
        }

        Same(leftLines, rightLines);
        return ops;

        void Same(int untilLeft, int untilRight)
        {
            while (x < untilLeft && y < untilRight && x < leftLines && y < rightLines)
            {
                ops.Add(new Op(' ', x++, y++));
            }

            (x, y) = (untilLeft, untilRight);
        }
    }

    private static int FileLines(DiffText text) => text.HasFinalNewline || text.Text.Length == 0 ? text.Count - 1 : text.Count;
}
