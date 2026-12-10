namespace DevTools.Core.Diff;

/// <summary>What the text comparison ignores.</summary>
/// <param name="IgnoreWhitespace">Lines that differ only in whitespace (anywhere in the line) are equal.</param>
/// <param name="IgnoreCase">Lines that differ only in letter case are equal.</param>
/// <param name="IgnoreLineEndings">CRLF, LF and CR line breaks are equal; off, a different line break changes the line.</param>
/// <param name="CollapseContext">Unchanged lines kept visible around a change when unchanged regions collapse.</param>
public sealed record DiffOptions(bool IgnoreWhitespace, bool IgnoreCase, bool IgnoreLineEndings, int CollapseContext = 3)
{
    /// <summary>Nothing ignored: what a patch must be built from, so applying it gives exactly the right side.</summary>
    public static readonly DiffOptions Exact = new(false, false, false);
}

/// <summary>Counts for the toolbar's <c>+added −removed ~modified</c>. A modified line counts once, as modified.</summary>
public sealed record DiffStats(int Added, int Removed, int Modified)
{
    public static readonly DiffStats None = new(0, 0, 0);
}

/// <summary>What a change does: only adds lines, only removes lines, or replaces lines with others.</summary>
public enum DiffKind
{
    Added,
    Removed,
    Modified,
}

/// <summary>
/// A changed part inside a modified line pair: characters <c>[LeftStart, LeftStart + LeftLength)</c> of the left line
/// became <c>[RightStart, RightStart + RightLength)</c> of the right line (0-based, within the line). Either length may be 0.
/// </summary>
public readonly record struct WordChange(int LeftStart, int LeftLength, int RightStart, int RightLength);

/// <summary>
/// One row of a change: a left line paired with the right line it became (modified), or a line on one side only.
/// Line indexes are 0-based; -1 means "no line on this side" (a filler row in the view).
/// </summary>
public sealed record DiffRow(int Left, int Right, IReadOnlyList<WordChange> Words)
{
    public bool IsPair => Left >= 0 && Right >= 0;
}

/// <summary>
/// A run of rows of the same shape inside a change — paired lines, left-only lines or right-only lines. Monaco draws one
/// mapping per segment, which is what keeps the rows after an insertion aligned (filler rows go exactly where the
/// insertion is, not at the end of the change).
/// </summary>
/// <param name="LeftStart">0-based first left line (for a right-only segment: the left line it sits before).</param>
/// <param name="LeftCount">Left lines in the segment (0 for right-only).</param>
/// <param name="RightStart">0-based first right line (for a left-only segment: the right line it sits before).</param>
/// <param name="RightCount">Right lines in the segment (0 for left-only).</param>
/// <param name="Rows">The rows, in order.</param>
public sealed record DiffSegment(int LeftStart, int LeftCount, int RightStart, int RightCount, IReadOnlyList<DiffRow> Rows);

/// <summary>
/// One change as the navigator counts it ("Change 2 of 3"): consecutive changed lines between two unchanged ones.
/// Lines <c>[LeftStart, LeftStart + LeftCount)</c> on the left were replaced by <c>[RightStart, RightStart + RightCount)</c>
/// on the right (0-based). An insertion has <c>LeftCount == 0</c> and <c>LeftStart</c> at the left line it goes before.
/// </summary>
public sealed record DiffBlock(int LeftStart, int LeftCount, int RightStart, int RightCount, IReadOnlyList<DiffRow> Rows)
{
    public DiffKind Kind => LeftCount == 0 ? DiffKind.Added : RightCount == 0 ? DiffKind.Removed : DiffKind.Modified;

    /// <summary>The rows grouped into same-shape runs (see <see cref="DiffSegment"/>).</summary>
    public IReadOnlyList<DiffSegment> Segments()
    {
        var segments = new List<DiffSegment>();
        var (left, right, i) = (LeftStart, RightStart, 0);
        while (i < Rows.Count)
        {
            var shape = Shape(Rows[i]);
            var j = i;
            while (j < Rows.Count && Shape(Rows[j]) == shape)
            {
                j++;
            }

            var rows = Rows.Skip(i).Take(j - i).ToList();
            var leftCount = shape is 0 or 1 ? rows.Count : 0;
            var rightCount = shape is 0 or 2 ? rows.Count : 0;
            segments.Add(new DiffSegment(left, leftCount, right, rightCount, rows));
            (left, right, i) = (left + leftCount, right + rightCount, j);
        }

        return segments;
    }

    private static int Shape(DiffRow row) => row.IsPair ? 0 : row.Left >= 0 ? 1 : 2;
}

/// <summary>The result of <see cref="TextDiff.Compute(string, string, DiffOptions)"/>: the changes, their counts, and the two sides they refer to.</summary>
public sealed record DiffResult(IReadOnlyList<DiffBlock> Blocks, DiffStats Stats)
{
    public DiffText Left { get; init; } = new("");

    public DiffText Right { get; init; } = new("");

    public bool IsIdentical => Blocks.Count == 0;

    /// <summary>
    /// The change at or after a 0-based left or right line, for "jump to the change under the caret". -1 when there is
    /// no change at all; past the last change, the last one.
    /// </summary>
    public int BlockAt(int line, bool right)
    {
        for (var i = 0; i < Blocks.Count; i++)
        {
            var b = Blocks[i];
            var (start, count) = right ? (b.RightStart, b.RightCount) : (b.LeftStart, b.LeftCount);
            if (line < start + Math.Max(1, count))
            {
                return i;
            }
        }

        return Blocks.Count - 1;
    }
}
