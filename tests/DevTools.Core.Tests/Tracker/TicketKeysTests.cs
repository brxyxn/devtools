using DevTools.Core.Tracker;

namespace DevTools.Core.Tests.Tracker;

public class TicketKeysTests
{
    [Theory]
    [InlineData("PAY-1423", true)]
    [InlineData("A1-2", true)]
    [InlineData("OPS-88", true)]
    [InlineData("ops-88", false)] // lower case is a word, not a key
    [InlineData("P-1", false)] // one letter is not a project key
    [InlineData("PAY-", false)]
    [InlineData("1PAY-2", false)]
    public void IsKey_accepts_jira_style_keys_only(string value, bool expected) =>
        Assert.Equal(expected, TicketKeys.IsKey(value));

    [Fact]
    public void Find_returns_every_key_in_order_and_ignores_keys_inside_words()
    {
        var keys = TicketKeys.Find("started PAY-1423, OPS-88 blocked; see xPAY-9 and PAY-12a and pre-PAY-7");

        Assert.Equal(["PAY-1423", "OPS-88"], keys);
    }

    [Fact]
    public void UrlFor_uses_the_prefix_template_then_the_wildcard()
    {
        var templates = new Dictionary<string, string>
        {
            ["PAY"] = "https://jira.example.com/browse/{key}",
            ["*"] = "https://tracker.example.com/{key}",
        };

        Assert.Equal("https://jira.example.com/browse/PAY-1423", TicketKeys.UrlFor("PAY-1423", templates));
        Assert.Equal("https://tracker.example.com/OPS-88", TicketKeys.UrlFor("OPS-88", templates));
        Assert.Null(TicketKeys.UrlFor("OPS-88", new Dictionary<string, string>()));
    }
}
