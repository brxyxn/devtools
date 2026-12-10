using DevTools.Core.Updates;

namespace DevTools.Core.Tests.Updates;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("0.1.1", "0.1.0", true)]
    [InlineData("v0.1.1", "0.1.0", true)]            // tags carry a "v"
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.1.1", false)]
    [InlineData("0.10.0", "0.9.0", true)]            // numbers, not text
    [InlineData("1.0.0", "1.0.0-beta.2", true)]      // a release outranks its pre-releases
    [InlineData("1.0.0-beta.10", "1.0.0-beta.2", true)]
    [InlineData("1.0.0-beta", "1.0.0-alpha", true)]
    [InlineData("1.0.0-beta.1", "1.0.0", false)]
    [InlineData("0.1.0+abc123", "0.1.0", false)]     // build metadata is ignored
    [InlineData("not-a-version", "0.1.0", false)]
    [InlineData("0.2.0", "dev", false)]              // an unknown current version never offers an update
    public void IsNewer(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, ReleaseVersion.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2.3-rc.1+sha", "1.2.3-rc.1")]
    public void Parses_and_prints_without_prefix_or_metadata(string text, string expected)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version));
        Assert.Equal(expected, version.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.2")]
    [InlineData("1.2.3-")]
    [InlineData("1.-2.3")]
    public void Rejects(string text)
    {
        Assert.False(ReleaseVersion.TryParse(text, out _));
    }
}
