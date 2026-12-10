using DevTools.Core.Diff;

namespace DevTools.UI.Editor;

/// <summary>
/// A <see cref="DiffResult"/> in the shape <c>setDiff</c> in codeEditor.js turns into Monaco line mappings. Lines and
/// columns are 1-based, as Monaco counts them.
/// </summary>
/// <param name="Request">The request number from <see cref="EditorCallbacks.OnDiffRequested"/>.</param>
/// <param name="LeftLength">Length of the left text that was compared (the browser checks it against its model).</param>
/// <param name="RightLength">Length of the right text that was compared.</param>
/// <param name="Current">The current change (accent bar), or -1.</param>
/// <param name="Blocks">One <c>[left, leftCount, right, rightCount]</c> per change, for navigation and » / «.</param>
/// <param name="Segments">
/// One <c>[left, leftCount, right, rightCount, …words]</c> per same-shape run of rows; words are 6-tuples
/// <c>leftLine, startColumn, endColumn, rightLine, startColumn, endColumn</c> (end exclusive).
/// </param>
// DEV NOTE: Blazor serialises interop arguments with System.Text.Json in camelCase, so `LeftLength` arrives in JS as
// `leftLength` — the same convention as ASP.NET Core's JSON APIs. int[][] becomes nested arrays, which keep a 5 MB
// diff's payload small compared with an object per row.
public sealed record DiffPayload(int Request, int LeftLength, int RightLength, int Current, int[][] Blocks, int[][] Segments)
{
    public static DiffPayload From(int request, DiffResult result, int current)
    {
        var blocks = result.Blocks.Select(b => new[] { b.LeftStart + 1, b.LeftCount, b.RightStart + 1, b.RightCount }).ToArray();
        var segments = result.Blocks.SelectMany(b => b.Segments()).Select(Segment).ToArray();
        return new DiffPayload(request, result.Left.Text.Length, result.Right.Text.Length, current, blocks, segments);
    }

    private static int[] Segment(DiffSegment s)
    {
        var values = new List<int>(4 + (s.LeftCount > 0 && s.RightCount > 0 ? s.Rows.Count * 6 : 0))
        {
            s.LeftStart + 1, s.LeftCount, s.RightStart + 1, s.RightCount,
        };
        foreach (var row in s.Rows.Where(r => r.IsPair))
        {
            foreach (var w in row.Words)
            {
                values.AddRange([row.Left + 1, w.LeftStart + 1, w.LeftStart + w.LeftLength + 1, row.Right + 1, w.RightStart + 1, w.RightStart + w.RightLength + 1]);
            }
        }

        return [.. values];
    }
}

/// <summary>Where the caret is in a diff editor: which side, and 1-based line and column.</summary>
public sealed record DiffCursor(DiffSide Side, int Line, int Column);

/// <summary>What a diff editor's <c>ComputeDiff</c> returns: the diff and the current change (or -1).</summary>
public sealed record DiffAnswer(DiffResult Result, int Current);
