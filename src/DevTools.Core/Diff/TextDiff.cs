using System.Buffers;

namespace DevTools.Core.Diff;

/// <summary>
/// Line-level diff of two texts, the way an IDE shows it: unchanged lines are matched first (patience diff on lines
/// that occur once on each side, Myers' O(ND) diff in between), then the lines inside each change are paired by
/// similarity, so an insertion in the middle of a change does not push the rows after it out of line.
/// </summary>
/// <remarks>
/// The earlier Text Diff paired blocks by index, so one inserted line misaligned everything after it, and counted a
/// modified line as both added and removed. Here a paired line is "modified" and counts once.
/// </remarks>
public static class TextDiff
{
    /// <summary>Myers' work limit per gap: (left + right lines) × edit distance. Past it the gap is one change.</summary>
    private const long MyersWorkLimit = 40_000_000;

    /// <summary>Largest change (left × right lines) whose rows are paired by similarity; larger ones pair by position.</summary>
    private const int PairingCells = 40_000;

    /// <summary>Paired lines with more tokens than this (left × right) are highlighted as a whole.</summary>
    private const int WordCells = 20_000;

    /// <summary>Two lines pair up when this much of them (common start + common end) is the same.</summary>
    private const double PairThreshold = 0.5;

    public static DiffResult Compute(string left, string right, DiffOptions o) => Compute(left, right, o, default);

    public static DiffResult Compute(string left, string right, DiffOptions o, CancellationToken ct)
    {
        var l = new DiffText(left);
        var r = new DiffText(right);
        var (a, b) = Keys(l, r, o);

        var matcher = new Matcher(a, b, ct);
        matcher.Run(0, a.Length, 0, b.Length);

        var blocks = new List<DiffBlock>();
        var (pa, pb) = (0, 0);
        foreach (var (x, y) in matcher.Matches.Append((a.Length, b.Length)))
        {
            if (x > pa || y > pb)
            {
                ct.ThrowIfCancellationRequested();
                var rows = PairRows(l, r, pa, x - pa, pb, y - pb, o);
                blocks.Add(new DiffBlock(pa, x - pa, pb, y - pb, rows));
            }

            (pa, pb) = (x + 1, y + 1);
        }

        int added = 0, removed = 0, modified = 0;
        foreach (var row in blocks.SelectMany(block => block.Rows))
        {
            if (row.IsPair)
            {
                modified++;
            }
            else if (row.Left >= 0)
            {
                removed++;
            }
            else
            {
                added++;
            }
        }

        return new DiffResult(blocks, new DiffStats(added, removed, modified)) { Left = l, Right = r };
    }

    // ---------- line keys ----------

    // Every distinct line (as the options see it) gets a small int, so the diff compares ints instead of strings.
    // DEV NOTE: GetAlternateLookup<ReadOnlySpan<char>>() (.NET 9) lets the Dictionary<string, int> be searched with a
    // span of the original text; a string is only made for a line the first time it is seen. Go gets this for free
    // (`m[string(b)]` does not allocate); TypeScript has no way to look a Map up by a slice.
    private static (int[] A, int[] B) Keys(DiffText left, DiffText right, DiffOptions o)
    {
        var ids = new Dictionary<string, int>(o.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var lookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        var buffer = o.IgnoreWhitespace ? ArrayPool<char>.Shared.Rent(256) : [];
        try
        {
            return (Side(left), Side(right));
        }
        finally
        {
            if (o.IgnoreWhitespace)
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
        }

        int[] Side(DiffText text)
        {
            var keys = new int[text.Count];
            for (var i = 0; i < keys.Length; i++)
            {
                var line = o.IgnoreLineEndings ? text.Line(i) : text.LineWithEnding(i);
                if (o.IgnoreWhitespace)
                {
                    line = buffer.AsSpan(0, StripWhitespace(line, ref buffer));
                }

                if (!lookup.TryGetValue(line, out var id))
                {
                    id = ids.Count;
                    lookup[line] = id;
                }

                keys[i] = id;
            }

            return keys;
        }
    }

    // Whitespace other than the line break itself, which IgnoreLineEndings decides about.
    // Copies the line without whitespace into the buffer (grown when needed) and returns the copied length.
    private static int StripWhitespace(ReadOnlySpan<char> line, ref char[] buffer)
    {
        if (buffer.Length < line.Length)
        {
            ArrayPool<char>.Shared.Return(buffer);
            buffer = ArrayPool<char>.Shared.Rent(line.Length);
        }

        var n = 0;
        foreach (var c in line)
        {
            if (!char.IsWhiteSpace(c) || c is '\n' or '\r')
            {
                buffer[n++] = c;
            }
        }

        return n;
    }

    // ---------- matching unchanged lines ----------

    /// <summary>Finds the unchanged line pairs, in order.</summary>
    private sealed class Matcher(int[] a, int[] b, CancellationToken ct)
    {
        public List<(int A, int B)> Matches { get; } = new(Math.Min(a.Length, b.Length));

        /// <summary>Matches a[aLo..aHi) against b[bLo..bHi): common start and end first, then the middle.</summary>
        public void Run(int aLo, int aHi, int bLo, int bHi)
        {
            while (aLo < aHi && bLo < bHi && a[aLo] == b[bLo])
            {
                Matches.Add((aLo++, bLo++));
            }

            var (sa, sb) = (aHi, bHi);
            while (sa > aLo && sb > bLo && a[sa - 1] == b[sb - 1])
            {
                (sa, sb) = (sa - 1, sb - 1);
            }

            if (sa > aLo && sb > bLo)
            {
                Middle(aLo, sa, bLo, sb);
            }

            for (var k = 0; k < aHi - sa; k++)
            {
                Matches.Add((sa + k, sb + k));
            }
        }

        // Patience diff: lines that occur exactly once on each side are reliable anchors (a "}" or blank line is not).
        // The longest run of anchors in the same order on both sides splits the gap; each piece is matched again.
        private void Middle(int aLo, int aHi, int bLo, int bHi)
        {
            ct.ThrowIfCancellationRequested();
            var anchors = UniqueAnchors(aLo, aHi, bLo, bHi);
            if (anchors.Count == 0)
            {
                Myers(aLo, aHi, bLo, bHi);
                return;
            }

            var (pa, pb) = (aLo, bLo);
            foreach (var (x, y) in anchors)
            {
                Run(pa, x, pb, y);
                Matches.Add((x, y));
                (pa, pb) = (x + 1, y + 1);
            }

            Run(pa, aHi, pb, bHi);
        }

        private List<(int A, int B)> UniqueAnchors(int aLo, int aHi, int bLo, int bHi)
        {
            // key → (count on the left, count on the right, last position left, last position right)
            var seen = new Dictionary<int, (int Ca, int Cb, int Pa, int Pb)>();
            for (var i = aLo; i < aHi; i++)
            {
                var v = seen.GetValueOrDefault(a[i]);
                seen[a[i]] = (v.Ca + 1, v.Cb, i, v.Pb);
            }

            for (var j = bLo; j < bHi; j++)
            {
                // DEV NOTE: TryGetValue + set would hash twice; CollectionsMarshal.GetValueRefOrNullRef hands out a ref
                // into the dictionary's storage (Go: a pointer into a map value, which Go itself does not allow).
                ref var v = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(seen, b[j]);
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref v))
                {
                    v = (v.Ca, v.Cb + 1, v.Pa, j);
                }
            }

            var unique = new List<(int A, int B)>();
            foreach (var v in seen.Values)
            {
                if (v.Ca == 1 && v.Cb == 1)
                {
                    unique.Add((v.Pa, v.Pb));
                }
            }

            unique.Sort((x, y) => x.A.CompareTo(y.A));
            return LongestIncreasing(unique);
        }

        // Longest subsequence with increasing B (patience sorting, O(n log n)).
        private static List<(int A, int B)> LongestIncreasing(List<(int A, int B)> items)
        {
            if (items.Count == 0)
            {
                return items;
            }

            var tails = new List<int>(); // index into items of the smallest tail of each pile
            var previous = new int[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                int lo = 0, hi = tails.Count;
                while (lo < hi)
                {
                    var mid = (lo + hi) / 2;
                    if (items[tails[mid]].B < items[i].B)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                previous[i] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count)
                {
                    tails.Add(i);
                }
                else
                {
                    tails[lo] = i;
                }
            }

            var result = new List<(int A, int B)>(tails.Count);
            for (var i = tails[^1]; i >= 0; i = previous[i])
            {
                result.Add(items[i]);
            }

            result.Reverse();
            return result;
        }

        // Myers' greedy O(ND) diff. Each round's furthest-reaching paths are kept (2d + 1 ints for round d) to walk
        // the edit script back. A gap too different to finish within the work limit becomes one change.
        private void Myers(int aLo, int aHi, int bLo, int bHi)
        {
            int n = aHi - aLo, m = bHi - bLo, max = n + m, offset = max + 1;
            var v = new int[2 * max + 3];
            var trace = new List<int[]>();
            for (var d = 0; d <= max; d++)
            {
                if ((long)max * d > MyersWorkLimit)
                {
                    return; // no matches: the whole gap is one change
                }

                if ((d & 255) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                trace.Add(v.AsSpan(offset - d, 2 * d + 1).ToArray());
                for (var k = -d; k <= d; k += 2)
                {
                    var x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                    var y = x - k;
                    while (x < n && y < m && a[aLo + x] == b[bLo + y])
                    {
                        (x, y) = (x + 1, y + 1);
                    }

                    v[offset + k] = x;
                    if (x >= n && y >= m)
                    {
                        Backtrack(trace, n, m, aLo, bLo);
                        return;
                    }
                }
            }
        }

        private void Backtrack(List<int[]> trace, int x, int y, int aLo, int bLo)
        {
            var found = new List<(int A, int B)>();
            for (var d = trace.Count - 1; d > 0; d--)
            {
                var previous = trace[d]; // the paths after round d - 1, indexed k + d
                var k = x - y;
                var prevK = k == -d || (k != d && previous[k - 1 + d] < previous[k + 1 + d]) ? k + 1 : k - 1;
                var prevX = previous[prevK + d];
                var prevY = prevX - prevK;
                while (x > prevX && y > prevY)
                {
                    (x, y) = (x - 1, y - 1);
                    found.Add((aLo + x, bLo + y));
                }

                (x, y) = (prevX, prevY);
            }

            while (x > 0 && y > 0)
            {
                (x, y) = (x - 1, y - 1);
                found.Add((aLo + x, bLo + y));
            }

            found.Reverse();
            Matches.AddRange(found);
        }
    }

    // ---------- rows inside a change ----------

    private static List<DiffRow> PairRows(DiffText l, DiffText r, int ls, int lc, int rs, int rc, DiffOptions o)
    {
        var rows = new List<DiffRow>(lc + rc);
        if (lc == 0 || rc == 0)
        {
            for (var i = 0; i < lc; i++)
            {
                rows.Add(new DiffRow(ls + i, -1, []));
            }

            for (var j = 0; j < rc; j++)
            {
                rows.Add(new DiffRow(-1, rs + j, []));
            }

            return rows;
        }

        var pairs = (long)lc * rc <= PairingCells ? AlignBySimilarity(l, r, ls, lc, rs, rc, o) : null;
        if (pairs is null || !pairs.Any(p => p.Left >= 0 && p.Right >= 0))
        {
            // Too large to align, or nothing alike: pair by position, the rest on one side (deletions first).
            pairs = [];
            var common = Math.Min(lc, rc);
            for (var i = 0; i < common; i++)
            {
                pairs.Add((ls + i, rs + i));
            }

            for (var i = common; i < lc; i++)
            {
                pairs.Add((ls + i, -1));
            }

            for (var j = common; j < rc; j++)
            {
                pairs.Add((-1, rs + j));
            }
        }

        foreach (var (left, right) in pairs)
        {
            rows.Add(new DiffRow(left, right, left >= 0 && right >= 0 ? Words(l.Line(left), r.Line(right), o) : []));
        }

        return rows;
    }

    // Needleman–Wunsch style: the alignment with the highest total similarity, pairing only lines that are alike.
    // Within a gap, removed lines come before added ones.
    private static List<(int Left, int Right)> AlignBySimilarity(DiffText l, DiffText r, int ls, int lc, int rs, int rc, DiffOptions o)
    {
        var sim = new double[lc, rc];
        var score = new double[lc + 1, rc + 1];
        for (var i = 1; i <= lc; i++)
        {
            for (var j = 1; j <= rc; j++)
            {
                var s = Similarity(l.Line(ls + i - 1), r.Line(rs + j - 1), o);
                sim[i - 1, j - 1] = s;
                var best = Math.Max(score[i - 1, j], score[i, j - 1]);
                if (s >= PairThreshold)
                {
                    best = Math.Max(best, score[i - 1, j - 1] + s);
                }

                score[i, j] = best;
            }
        }

        var path = new List<(int, int)>(lc + rc);
        int x = lc, y = rc;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && sim[x - 1, y - 1] >= PairThreshold && score[x, y] == score[x - 1, y - 1] + sim[x - 1, y - 1])
            {
                path.Add((ls + x - 1, rs + y - 1));
                (x, y) = (x - 1, y - 1);
            }
            else if (y > 0 && (x == 0 || score[x, y] == score[x, y - 1]))
            {
                path.Add((-1, rs + y - 1));
                y--;
            }
            else
            {
                path.Add((ls + x - 1, -1));
                x--;
            }
        }

        path.Reverse();
        return path;
    }

    // How alike two lines are, 0…1: the common start plus the common end, over their average length. Cheap, and it
    // is what makes `"TimeoutSeconds": 30,` pair with `"TimeoutSeconds": 45,` but not with `"UseLegacyTax": true,`.
    private static double Similarity(ReadOnlySpan<char> a, ReadOnlySpan<char> b, DiffOptions o)
    {
        a = a.Trim();
        b = b.Trim();
        if (a.Length == 0 && b.Length == 0)
        {
            return 1;
        }

        var shorter = Math.Min(a.Length, b.Length);
        var prefix = 0;
        while (prefix < shorter && Same(a[prefix], b[prefix], o))
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < shorter - prefix && Same(a[^(suffix + 1)], b[^(suffix + 1)], o))
        {
            suffix++;
        }

        return 2.0 * (prefix + suffix) / (a.Length + b.Length);
    }

    private static bool Same(char x, char y, DiffOptions o) =>
        x == y || (o.IgnoreCase && char.ToUpperInvariant(x) == char.ToUpperInvariant(y));

    // ---------- words inside a modified line ----------

    // Tokens: runs of letters/digits/_, runs of whitespace, and single punctuation characters. The longest common
    // token sequence is unchanged; the gaps between kept tokens are the highlighted word changes.
    private static IReadOnlyList<WordChange> Words(ReadOnlySpan<char> left, ReadOnlySpan<char> right, DiffOptions o)
    {
        var ta = Tokens(left, o);
        var tb = Tokens(right, o);
        if ((long)ta.Count * tb.Count > WordCells)
        {
            return [new WordChange(0, left.Length, 0, right.Length)];
        }

        var lcs = new int[ta.Count + 1, tb.Count + 1];
        for (var i = ta.Count - 1; i >= 0; i--)
        {
            for (var j = tb.Count - 1; j >= 0; j--)
            {
                lcs[i, j] = TokenEquals(left, ta[i], right, tb[j], o) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var changes = new List<WordChange>();
        int x = 0, y = 0, gapX = 0, gapY = 0; // gap: where the current run of unmatched tokens starts (char offsets)
        while (x < ta.Count || y < tb.Count)
        {
            if (x < ta.Count && y < tb.Count && TokenEquals(left, ta[x], right, tb[y], o))
            {
                AddGap(changes, left, gapX, ta[x].Start, right, gapY, tb[y].Start, o);
                (gapX, gapY) = (ta[x].Start + ta[x].Length, tb[y].Start + tb[y].Length);
                (x, y) = (x + 1, y + 1);
            }
            else if (y < tb.Count && (x == ta.Count || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                y++;
            }
            else
            {
                x++;
            }
        }

        AddGap(changes, left, gapX, left.Length, right, gapY, right.Length, o);
        return changes;
    }

    // The characters between the end of the last kept token and the start of the next one, on each side.
    // DEV NOTE: a static helper, not a local function: a local function may not capture a span (ReadOnlySpan is a
    // `ref struct` that lives only on the stack, so no closure may hold it — Go's escape analysis decides this for you).
    private static void AddGap(List<WordChange> changes, ReadOnlySpan<char> left, int startX, int endX, ReadOnlySpan<char> right, int startY, int endY, DiffOptions o)
    {
        var (lx, ly) = (Trimmed(left, startX, endX, o), Trimmed(right, startY, endY, o));
        if (lx.Length > 0 || ly.Length > 0)
        {
            changes.Add(new WordChange(lx.Start, lx.Length, ly.Start, ly.Length));
        }
    }

    // With Ignore whitespace, whitespace around a change is not part of it.
    private static (int Start, int Length) Trimmed(ReadOnlySpan<char> line, int start, int end, DiffOptions o)
    {
        if (o.IgnoreWhitespace)
        {
            while (start < end && char.IsWhiteSpace(line[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(line[end - 1]))
            {
                end--;
            }
        }

        return (start, end - start);
    }

    private static List<(int Start, int Length)> Tokens(ReadOnlySpan<char> line, DiffOptions o)
    {
        var tokens = new List<(int, int)>();
        var i = 0;
        while (i < line.Length)
        {
            var start = i;
            var c = line[i];
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                {
                    i++;
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                while (i < line.Length && char.IsWhiteSpace(line[i]))
                {
                    i++;
                }

                if (o.IgnoreWhitespace)
                {
                    continue; // whitespace never counts as a change
                }
            }
            else
            {
                i++;
            }

            tokens.Add((start, i - start));
        }

        return tokens;
    }

    private static bool TokenEquals(ReadOnlySpan<char> a, (int Start, int Length) x, ReadOnlySpan<char> b, (int Start, int Length) y, DiffOptions o) =>
        a.Slice(x.Start, x.Length).Equals(b.Slice(y.Start, y.Length), o.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
