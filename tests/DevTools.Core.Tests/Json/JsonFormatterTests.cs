using DevTools.Core.Json;

namespace DevTools.Core.Tests.Json;

public class JsonFormatterTests
{
    [Fact]
    public void Reindents_without_touching_numbers_or_strings()
    {
        var input = "{\"price\":89.0,\"big\":1E5,\"s\":\"a\\nb \\\"q\\\" ü\",\"e\":{},\"l\":[ ],\"n\":[1,[2]]}";

        var output = JsonFormatter.Format(input);

        Assert.Equal("""
            {
              "price": 89.0,
              "big": 1E5,
              "s": "a\nb \"q\" ü",
              "e": {},
              "l": [],
              "n": [
                1,
                [
                  2
                ]
              ]
            }
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void Uses_the_given_indent_and_line_ending()
    {
        Assert.Equal("[\r\n\t1\r\n]", JsonFormatter.Format("[1]", new JsonIndent("\t"), "\r\n"));
    }

    [Theory]
    [InlineData("{\n    \"a\": 1\n}", "4 spaces")]
    [InlineData("{\n\t\"a\": 1\n}", "Tabs")]
    [InlineData("{\"a\":1}", "2 spaces")]
    [InlineData("{\r\n  \"a\": 1\r\n}", "2 spaces")]
    public void Detects_the_indent(string text, string label) =>
        Assert.Equal(label, JsonFormatter.DetectIndent(text).Label);

    [Fact]
    public void Detects_crlf() =>
        Assert.Equal("\r\n", JsonFormatter.DetectNewLine("{\r\n}"));
}
