using System.Text;
using DevTools.Core.Diff;

namespace DevTools.Core.Tests.Diff;

/// <summary>The v1.8.0 spec's TextDiff cases: alignment, stats, ignore options, empty sides, 5 MB inputs.</summary>
public class TextDiffTests
{
    private static readonly DiffOptions _exact = DiffOptions.Exact;

    private static DiffResult Diff(string left, string right, DiffOptions o) =>
        TextDiff.Compute(left, right, o, TestContext.Current.CancellationToken);

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    // ---------- the mockup sample ----------

    [Fact]
    public void Sample_has_three_changes_and_stats_plus4_minus1_mod4()
    {
        var r = Diff(DiffSamples.Left, DiffSamples.Right, new DiffViewOptions().Text);

        Assert.Equal(3, r.Blocks.Count);
        Assert.Equal(new DiffStats(Added: 4, Removed: 1, Modified: 4), r.Stats);
        Assert.Equal([DiffKind.Modified, DiffKind.Modified, DiffKind.Modified], r.Blocks.Select(b => b.Kind));
        Assert.Equal("36 lines · LF", DiffLabels.SideInfo(r.Left));
        Assert.Equal("39 lines · LF", DiffLabels.SideInfo(r.Right));
    }

    [Fact]
    public void Insertion_inside_a_modified_block_keeps_later_rows_aligned()
    {
        var r = Diff(DiffSamples.Left, DiffSamples.Right, new DiffViewOptions().Text);
        var checkout = r.Blocks[2];

        // UseLegacyTax removed; TimeoutSeconds and Retries paired with their new versions; CircuitBreaker's 4 lines added.
        Assert.Equal(
            [(12, -1), (13, 12), (14, 13), (-1, 14), (-1, 15), (-1, 16), (-1, 17)],
            checkout.Rows.Select(row => (row.Left, row.Right)));
        Assert.Equal([(12, 1, 12, 0), (13, 2, 12, 2), (15, 0, 14, 4)],
            checkout.Segments().Select(s => (s.LeftStart, s.LeftCount, s.RightStart, s.RightCount)));

        // After the change, the rows line up again: "  }," (left line 16) is right line 19, and so on to the end.
        Assert.Equal(15, checkout.LeftStart + checkout.LeftCount);
        Assert.Equal(18, checkout.RightStart + checkout.RightCount);
    }

    [Fact]
    public void Lines_inserted_in_the_middle_of_a_block_do_not_shift_the_pairs_after_them()
    {
        var left = Lines("a", "alpha = 1", "beta = 2", "gamma = 3", "z");
        var right = Lines("a", "alpha = 10", "new line one", "new line two", "beta = 20", "gamma = 30", "z");

        var block = Assert.Single(Diff(left, right, _exact).Blocks);

        Assert.Equal([(1, 1), (-1, 2), (-1, 3), (2, 4), (3, 5)], block.Rows.Select(row => (row.Left, row.Right)));
    }

    [Fact]
    public void A_modified_line_counts_once()
    {
        var r = Diff(Lines("one", "two", "three"), Lines("one", "TWO!", "three"), _exact);

        Assert.Equal(new DiffStats(0, 0, 1), r.Stats);
        var row = Assert.Single(Assert.Single(r.Blocks).Rows);
        Assert.True(row.IsPair);
    }

    [Fact]
    public void Lines_with_nothing_in_common_still_pair_when_both_sides_have_lines()
    {
        var r = Diff(Lines("x", "abc", "y"), Lines("x", "123", "y"), _exact);

        Assert.Equal(new DiffStats(0, 0, 1), r.Stats);
    }

    [Fact]
    public void Word_changes_mark_only_the_changed_value()
    {
        var r = Diff("  \"TimeoutSeconds\": 30,\n", "  \"TimeoutSeconds\": 45,\n", _exact);

        var word = Assert.Single(Assert.Single(Assert.Single(r.Blocks).Rows).Words);
        Assert.Equal(new WordChange(20, 2, 20, 2), word);
    }

    [Fact]
    public void Pure_additions_and_removals_are_their_own_kind()
    {
        var r = Diff(Lines("a", "b", "c"), Lines("a", "c", "d"), _exact);

        Assert.Equal([DiffKind.Removed, DiffKind.Added], r.Blocks.Select(b => b.Kind));
        Assert.Equal(new DiffStats(1, 1, 0), r.Stats);
        Assert.Equal((1, 1, 1, 0), (r.Blocks[0].LeftStart, r.Blocks[0].LeftCount, r.Blocks[0].RightStart, r.Blocks[0].RightCount));
        Assert.Equal((3, 0, 2, 1), (r.Blocks[1].LeftStart, r.Blocks[1].LeftCount, r.Blocks[1].RightStart, r.Blocks[1].RightCount));
    }

    [Fact]
    public void Repeated_lines_are_matched_without_crossing()
    {
        var left = Lines("}", "}", "x", "}", "}");
        var right = Lines("}", "x", "}", "}", "}");

        var r = Diff(left, right, _exact);

        Assert.Equal(new DiffStats(1, 1, 0), r.Stats);
    }

    // ---------- ignore options ----------

    [Fact]
    public void Ignore_whitespace_makes_lines_that_differ_in_whitespace_equal()
    {
        var (left, right) = (Lines("if (a == b) {", "  return;"), Lines("if (a==b)  {", "\treturn;"));

        Assert.Equal(2, Diff(left, right, _exact).Stats.Modified);
        Assert.True(Diff(left, right, _exact with { IgnoreWhitespace = true }).IsIdentical);
    }

    [Fact]
    public void Ignore_case_makes_lines_that_differ_in_case_equal()
    {
        var (left, right) = (Lines("SELECT * FROM Orders"), Lines("select * from orders"));

        Assert.False(Diff(left, right, _exact).IsIdentical);
        Assert.True(Diff(left, right, _exact with { IgnoreCase = true }).IsIdentical);
    }

    [Fact]
    public void CRLF_and_LF_inputs_are_equal_when_ignoring_line_endings()
    {
        var lf = Lines("one", "two", "three");
        var crlf = lf.ReplaceLineEndings("\r\n");

        var exact = Diff(lf, crlf, _exact);
        Assert.Equal(3, exact.Stats.Modified);
        Assert.Equal("3 lines · CRLF", DiffLabels.SideInfo(exact.Right));

        Assert.True(Diff(lf, crlf, _exact with { IgnoreLineEndings = true }).IsIdentical);
    }

    [Fact]
    public void Ignore_options_combine()
    {
        var r = Diff("Hello  World\r\n", "hello world\n", new DiffOptions(true, true, true));

        Assert.True(r.IsIdentical);
    }

    // ---------- edges ----------

    [Fact]
    public void Empty_sides()
    {
        Assert.True(Diff("", "", _exact).IsIdentical);

        var added = Diff("", Lines("a", "b"), _exact);
        Assert.Equal(new DiffStats(Added: 2, Removed: 0, Modified: 0), added.Stats);
        Assert.Equal(0, added.Left.DisplayCount);

        var removed = Diff("x\ny", "", _exact);
        Assert.Single(removed.Blocks);
        Assert.Equal(DiffKind.Modified, removed.Blocks[0].Kind);
    }

    [Fact]
    public void Missing_final_newline_is_a_change_unless_line_endings_are_ignored()
    {
        Assert.False(Diff("a\nb", "a\nb\n", _exact).IsIdentical);
        Assert.Equal(1, Diff("a\nb", "a\nb\n", _exact with { IgnoreLineEndings = true }).Stats.Added);
    }

    [Fact]
    public void Block_at_finds_the_change_under_a_line()
    {
        var r = Diff(DiffSamples.Left, DiffSamples.Right, new DiffViewOptions().Text);

        Assert.Equal(0, r.BlockAt(0, right: true));
        Assert.Equal(1, r.BlockAt(8, right: true));
        Assert.Equal(2, r.BlockAt(15, right: true));
        Assert.Equal(2, r.BlockAt(30, right: true));
    }

    // ---------- size ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Five_megabyte_inputs_finish_in_under_a_second()
    {
        var (left, right) = BigPair(5 * 1024 * 1024);
        DiffResult? result = null;
        PerfBudget.Within(TimeSpan.FromSeconds(1), "5 MB diff", () => result = Diff(left, right, new DiffViewOptions().Text));


        Assert.True(result!.Blocks.Count > 50);
    }

    [Fact]
    public void Large_inputs_with_many_changes_are_aligned()
    {
        var (left, right) = BigPair(200_000);

        var r = Diff(left, right, _exact);

        Assert.All(r.Blocks, b => Assert.True(b.LeftCount <= 2 && b.RightCount <= 3, $"block {b.LeftStart}: {b.LeftCount}/{b.RightCount}"));
    }

    // Log-like lines; every 97th line changed, every 211th removed, a line added every 503 lines.
    private static (string Left, string Right) BigPair(int bytes)
    {
        var left = new StringBuilder(bytes + 100);
        var right = new StringBuilder(bytes + 100);
        for (var i = 0; left.Length < bytes; i++)
        {
            var line = $"2026-12-06T09:{i % 60:00}:{i % 59:00}Z INFO request {i} handled in {i % 300} ms by worker-{i % 8}\n";
            left.Append(line);
            if (i % 211 == 0)
            {
                continue;
            }

            right.Append(i % 97 == 0 ? line.Replace("INFO", "WARN") : line);
            if (i % 503 == 0)
            {
                right.Append("    retry scheduled for request ").Append(i).Append('\n');
            }
        }

        return (left.ToString(), right.ToString());
    }
}
