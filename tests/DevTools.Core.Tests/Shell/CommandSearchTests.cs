using DevTools.Core.Shell;

namespace DevTools.Core.Tests.Shell;

public class CommandSearchTests
{
    [Theory]
    [InlineData("Settings: AI providers", "", true)]
    [InlineData("Settings: AI providers", "set ai", true)]
    [InlineData("Settings: AI providers", "AI SET", true)]
    [InlineData("Settings: AI providers", "voice", false)]
    [InlineData("Toggle sidebar", "  side  ", true)]
    public void Matches_needs_every_word_in_any_order(string text, string query, bool expected)
    {
        Assert.Equal(expected, CommandSearch.Matches(text, query));
    }

    [Fact]
    public void Highlight_marks_every_word_hit()
    {
        var runs = CommandSearch.Highlight("Open Settings", "set op");

        Assert.Equal(
            [new TextRun("Op", true), new TextRun("en ", false), new TextRun("Set", true), new TextRun("tings", false)],
            runs);
    }

    [Fact]
    public void Highlight_merges_overlapping_hits_and_handles_empty_query()
    {
        Assert.Equal([new TextRun("abcd", true)], CommandSearch.Highlight("abcd", "abc bcd"));
        Assert.Equal([new TextRun("Home", false)], CommandSearch.Highlight("Home", null));
    }
}
