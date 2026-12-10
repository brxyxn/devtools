using System.Text.Json;
using System.Text.RegularExpressions;
using DevTools.Core.RegexChecker;

namespace DevTools.Core.Tests.RegexChecker;

/// <summary>Wording, offset ↔ position mapping and saved state.</summary>
public class RegexTextTests
{
    [Theory]
    [InlineData(0, 0, "0 matches")]
    [InlineData(1, 1, "1 match")]
    [InlineData(5, 5, "5 matches")]
    [InlineData(10_000, 48_213, "10,000+ matches")]
    public void Match_count(int listed, int total, string expected) => Assert.Equal(expected, RegexText.MatchCount(listed, total));

    [Fact]
    public void Status_timeout_and_truncation_wording()
    {
        var ok = new RegexRunResult.Ok([], [], 0, null, [], TimeSpan.FromMilliseconds(0.3));
        Assert.Equal("✓ 0 matches · 0.3 ms", RegexText.OkStatus(ok));
        Assert.Equal("Showing first 10,000 of 48,213", RegexText.Truncated(10_000, 48_213));
        Assert.Equal(["100 ms", "250 ms", "1 s", "5 s"], RegexLimits.TimeoutChoicesMs.Select(RegexText.Timeout));
        Assert.Equal("<0.1 ms", RegexText.Duration(TimeSpan.FromMilliseconds(0.04)));
        Assert.Equal("12 ms", RegexText.Duration(TimeSpan.FromMilliseconds(12.4)));
    }

    [Fact]
    public void Timeout_title_names_the_fragment_when_there_is_a_hint()
    {
        var hint = new BacktrackingHint(1, 5, "(a+)+", "(?>a+)+", "a+");

        Assert.Equal("Match timed out after 250 ms — catastrophic backtracking likely in (a+)+",
            RegexText.TimeoutTitle(new RegexRunResult.TimedOut(TimeSpan.FromMilliseconds(250), hint)));
        Assert.Equal("Match timed out after 1 s", RegexText.TimeoutTitle(new RegexRunResult.TimedOut(TimeSpan.FromSeconds(1), null)));
    }

    [Fact]
    public void Group_heads_and_text_stats()
    {
        Assert.Equal("key $1", RegexText.GroupHead(new GroupInfo(1, "key", true)));
        Assert.Equal("$2", RegexText.GroupHead(new GroupInfo(2, "2", false)));
        Assert.Equal("5 lines · 244 chars", RegexText.TextStats(RegexSamples.Text));
        Assert.Equal("1 line · 53 chars", RegexText.TextStats(RegexSamples.CatastrophicText));
        Assert.Equal("Restored pattern · last test text (3.2 MB) was too large to keep", RegexText.TooLargeToKeep(3_355_443));
    }

    [Fact]
    public void Offsets_map_to_lines_and_columns_with_any_line_end()
    {
        var lf = new TextPositions(RegexSamples.Text);
        Assert.Equal((1, 9), lf.At(8));
        Assert.Equal((4, 9), lf.At(134));
        Assert.Equal((5, 9), lf.At(203));

        var crlf = new TextPositions(RegexSamples.Text.ReplaceLineEndings("\r\n"));
        Assert.Equal((2, 9), crlf.At(54));
        Assert.Equal((5, 9), crlf.At(207));

        Assert.Equal((2, 1), new TextPositions("a\rb").At(2));
    }

    [Fact]
    public void A_range_across_lines_is_split_into_pieces_without_the_breaks()
    {
        var positions = new TextPositions("ab\r\ncd\nef");

        Assert.Equal([(1, 2, 3), (2, 1, 3), (3, 1, 2)], positions.Pieces(1, 8 - 1));
        Assert.Equal([(1, 1, 3)], positions.Pieces(0, 4)); // "ab\r\n": the break alone adds nothing
        Assert.Empty(positions.Pieces(3, 0));
    }

    [Fact]
    public void Saved_state_uses_the_spec_wire_names_and_falls_back_on_bad_values()
    {
        var json = JsonSerializer.Serialize(new RegexSavedState("a", (int)RegexOptions.IgnoreCase, 1000, "$1", false, 3));
        Assert.Equal("""{"pattern":"a","options":1,"timeoutMs":1000,"replacement":"$1","replaceVisible":false,"selectedMatch":3}""", json);

        var odd = new RegexSavedState(Options: (int)(RegexOptions.Compiled | RegexOptions.Multiline), TimeoutMs: 7);
        Assert.Equal(RegexOptions.Multiline, odd.OptionsValue);
        Assert.Equal(250, odd.TimeoutValue);
    }

    [Fact]
    public void Every_flag_chip_names_a_RegexOptions_member()
    {
        Assert.Equal(6, RegexText.Flags.Count);
        Assert.All(RegexText.Flags, f => Assert.Equal(f.Option.ToString(), f.Name));
    }
}
