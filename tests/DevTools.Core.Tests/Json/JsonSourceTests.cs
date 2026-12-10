using System.Text;
using System.Text.Json;
using DevTools.Core.Json;

namespace DevTools.Core.Tests.Json;

public class JsonSourceTests
{
    // Every parse gets the test's cancellation token (xUnit cancels it when the run is aborted).
    private static JsonParseResult Parse(string text, JsonSourceOptions? options = null, CancellationToken? ct = null) =>
        JsonSource.Parse(text, options, ct ?? TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("0")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("-0.5e+10")]
    [InlineData(" { \"a\" : [ true , false , null , { } , [ ] ] } ")]
    public void Valid_roots_parse(string text)
    {
        var result = Parse(text);

        Assert.True(result.IsValid, result.Error?.Describe());
    }

    [Fact]
    public void Nesting_256_deep_is_valid_and_257_is_not()
    {
        Assert.True(Parse(new string('[', 256) + new string(']', 256)).IsValid);

        var tooDeep = Parse(new string('[', 257) + new string(']', 257));
        Assert.Equal("max-depth", tooDeep.Error?.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Empty_and_whitespace_only_are_empty_not_errors(string text)
    {
        var result = Parse(text);

        Assert.True(result.IsEmpty);
        Assert.Null(result.Error);
    }

    // Code, line, column, message for each kind of mistake.
    [Theory]
    [InlineData("{\"a\": 1 \"b\": 2}", "expected-comma-or-brace", 1, 9, "Expected ',' or '}' after property value")]
    [InlineData("[1 2]", "expected-comma-or-bracket", 1, 4, "Expected ',' or ']' after array item")]
    [InlineData("{\"a\":1,}", "trailing-comma", 1, 8, "Expected a property name after ','")]
    [InlineData("[1,]", "trailing-comma", 1, 4, "Unexpected ']'. Expected '{', '[' or a value")]
    [InlineData("{\"a\" 1}", "expected-colon", 1, 6, "Expected ':' after property name")]
    [InlineData("{\"a\":1", "unexpected-end", 1, 7, "Unexpected end of input. Expected ',' or '}'")]
    [InlineData("{} x", "extra-content", 1, 4, "Unexpected content after the root value")]
    [InlineData("{'a':1}", "expected-property-name", 1, 2, "Expected a property name or '}' after '{'")]
    [InlineData("['a']", "unexpected-character", 1, 2, "Unexpected '''. Expected '{', '[' or a value")]
    [InlineData("[NaN]", "unexpected-character", 1, 2, "Unexpected 'N'. Expected '{', '[' or a value")]
    [InlineData("[01]", "invalid-number", 1, 2, "Invalid number '01'")]
    [InlineData("[-]", "invalid-number", 1, 2, "Invalid number '-'")]
    [InlineData("[1.]", "invalid-number", 1, 2, "Invalid number '1.'")]
    [InlineData("[\"\\x\"]", "invalid-escape", 1, 3, "Invalid escape sequence '\\x'")]
    [InlineData("[\"abc", "unterminated-string", 1, 2, "Unterminated string")]
    [InlineData("[\"a\tb\"]", "control-character", 1, 4, "Unescaped control character U+0009 in string")]
    [InlineData("// note\n{}", "comment", 1, 1, "Comments are not allowed in JSON")]
    [InlineData("{\"a\":1 // note\n}", "comment", 1, 8, "Comments are not allowed in JSON")]
    [InlineData("[tru]", "invalid-literal", 1, 2, "Invalid value 'tru'")]
    [InlineData("<!DOCTYPE html>", "unexpected-character", 1, 1, "Unexpected '<'. Expected '{', '[' or a value")]
    public void Each_mistake_has_its_message_and_exact_position(string text, string code, int line, int column, string message)
    {
        var error = Parse(text).Error;

        Assert.NotNull(error);
        Assert.Equal(code, error.Code);
        Assert.Equal(new TextPosition(line, column), error.At);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void Unclosed_object_at_the_end_names_where_it_was_opened()
    {
        var error = Parse("{\n  \"a\": {\n    \"b\": 1\n  }\n").Error!;

        Assert.StartsWith("Unexpected end of input", error.Message);
        Assert.Equal("'{' opened at line 1, column 1 is never closed.", error.Hint);
    }

    [Fact]
    public void Hints_explain_quotes_trailing_commas_and_nan()
    {
        Assert.Equal("Strings must use double quotes.", Parse("{'a':1}").Error!.Hint);
        Assert.Equal("Trailing comma after 2 on line 1.", Parse("[1, 2,]").Error!.Hint);
        Assert.Contains("NaN", Parse("[NaN]").Error!.Hint);
    }

    [Fact]
    public void Columns_count_utf16_chars_not_bytes()
    {
        // ü is 2 bytes in UTF-8 but one char: the trailing '}' is column 9, not 10.
        Assert.Equal(new TextPosition(1, 9), Parse("{\"ü\": 1,}").Error!.At);

        // A tab counts as 1; an emoji (a surrogate pair) as 2, as in Monaco and JavaScript.
        var error = Parse("[\t\"😀\" 1]").Error!;
        Assert.Equal(new TextPosition(1, 8), error.At);
    }

    [Fact]
    public void Crlf_and_lf_give_the_same_lines()
    {
        var lf = Parse("{\n\"a\": 1\n\"b\": 2}").Error!;
        var crlf = Parse("{\r\n\"a\": 1\r\n\"b\": 2}").Error!;

        Assert.Equal(new TextPosition(3, 1), lf.At);
        Assert.Equal(lf.At, crlf.At);
    }

    [Fact]
    public void A_byte_order_mark_is_skipped()
    {
        Assert.True(Parse((char)0xFEFF + "{\"a\": 1}").IsValid);
    }

    [Fact]
    public void Options_allow_comments_and_trailing_commas()
    {
        var options = new JsonSourceOptions(AllowComments: true, AllowTrailingCommas: true);

        Assert.True(Parse("// c\n{\"a\": [1, 2,], /* x */ \"b\": 2,}", options).IsValid);
    }

    [Fact]
    public void Counts_keys_depth_arrays_and_items()
    {
        var counts = Parse("{\"a\": [1, {\"b\": [2, 3]}], \"c\": {}}").Counts!;

        Assert.Equal(new JsonCounts(Keys: 3, MaxDepth: 4, Arrays: 2, ArrayItems: 4, Nodes: 8), counts);
    }

    [Fact]
    public void Tree_finds_values_by_path_and_keeps_raw_text()
    {
        var tree = Parse("{\n  \"a b\": [10, 89.0],\n  \"c\": {\"d\\u0065\": \"x\\ny\"}\n}").Tree!;

        Assert.Equal(new TextPosition(2, 15), tree.PositionOf("$['a b'][1]"));
        Assert.Equal("89.0", tree.RawText(tree.Find(["a b", "1"]).Node));
        var (node, found) = tree.Find(["c", "de"]);
        Assert.True(found);
        Assert.Equal("\"x\\ny\"", tree.RawText(node));
    }

    [Fact]
    public void Cancellation_stops_a_large_parse()
    {
        var big = "[" + string.Join(",", Enumerable.Repeat("123456", 2_000_000)) + "]";
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => Parse(big, ct: cts.Token));
    }

    // Cross-check: this parser accepts exactly what System.Text.Json accepts (strict mode).
    [Theory]
    [InlineData("{\"a\":[1,2,{\"b\":null}],\"c\":\"\\u00e9\\n\"}")]
    [InlineData("[1e5, -0, 0.0, 1E-2, true]")]
    [InlineData("[1,]")]
    [InlineData("{\"a\":01}")]
    [InlineData("[\"\\u12\"]")]
    [InlineData("[1 2]")]
    [InlineData("{\"a\":1}}")]
    [InlineData("[.5]")]
    [InlineData("[+1]")]
    [InlineData("\"tab\there\"")]
    public void Agrees_with_JsonDocument(string text)
    {
        bool systemTextJson;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 256 });
            systemTextJson = true;
        }
        catch (JsonException)
        {
            systemTextJson = false;
        }

        Assert.Equal(systemTextJson, Parse(text).IsValid);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_megabytes_validates_quickly()
    {
        var sb = new StringBuilder("[");
        for (var i = 0; sb.Length < 10_000_000; i++)
        {
            sb.Append("{\"id\":").Append(i).Append(",\"name\":\"item ").Append(i).Append("\",\"ok\":true},");
        }

        sb.Length--;
        sb.Append(']');
        var text = sb.ToString();
        PerfBudget.Within(TimeSpan.FromMilliseconds(300), "10 MB validate", () =>
        {
            var result = Parse(text, JsonSourceOptions.Strict with { BuildTree = false });
            Assert.True(result.IsValid);
            return result.Elapsed;
        });
    }
}
