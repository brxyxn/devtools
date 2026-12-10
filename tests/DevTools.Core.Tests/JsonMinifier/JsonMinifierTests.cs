using System.Text;
using System.Text.Json;
using DevTools.Core.Json;
using DevTools.Core.JsonMinifier;

namespace DevTools.Core.Tests.JsonMinifier;

/// <summary>The v1.2.0 spec's formatter cases: layout, fidelity, sort keys, JSONC, errors, sizes and names.</summary>
public class JsonMinifierTests
{
    private static readonly JsonFormatOptions _minify = new();
    private static readonly JsonFormatOptions _pretty2 = new(JsonLayout.Pretty, IndentStyle.TwoSpaces);
    private static readonly JsonFormatOptions _pretty4 = new(JsonLayout.Pretty, IndentStyle.FourSpaces);
    private static readonly JsonFormatOptions _prettyTab = new(JsonLayout.Pretty, IndentStyle.Tab);

    private static JsonFormatResult Format(string text, JsonFormatOptions options) =>
        JsonFormatter.Format(text, options, Xunit.TestContext.Current.CancellationToken);

    private static string Run(string text, JsonFormatOptions options)
    {
        var result = Format(text, options);
        Assert.Null(result.Error);
        return result.Output!;
    }

    // ---------- layout ----------

    [Fact]
    public void Minify_removes_all_whitespace_between_tokens()
    {
        Assert.Equal("""{"a":[1,2]}""", Run("""{ "a" : [ 1 , 2 ] }""", _minify));
    }

    [Fact]
    public void Pretty_print_uses_the_chosen_indent()
    {
        const string input = """{"a":[1,{"b":null}],"c":"x"}""";

        Assert.Equal("{\n  \"a\": [\n    1,\n    {\n      \"b\": null\n    }\n  ],\n  \"c\": \"x\"\n}", Run(input, _pretty2));
        Assert.Equal("{\n    \"a\": [\n        1,\n        {\n            \"b\": null\n        }\n    ],\n    \"c\": \"x\"\n}", Run(input, _pretty4));
        Assert.Equal("{\n\t\"a\": [\n\t\t1,\n\t\t{\n\t\t\t\"b\": null\n\t\t}\n\t],\n\t\"c\": \"x\"\n}", Run(input, _prettyTab));
    }

    [Theory]
    [InlineData("{ }", "{}")]
    [InlineData("[\n\n]", "[]")]
    [InlineData("""{"a": { }, "b": [ ]}""", "{\n  \"a\": {},\n  \"b\": []\n}")]
    public void Empty_containers_stay_on_one_line(string input, string pretty)
    {
        Assert.Equal(pretty, Run(input, _pretty2));
        Assert.DoesNotContain(" ", Run(input, _minify));
    }

    [Theory]
    [InlineData("  \"x\"  ", "\"x\"")]
    [InlineData("\n0\n", "0")]
    [InlineData(" null", "null")]
    public void Scalar_roots_are_kept(string input, string expected)
    {
        Assert.Equal(expected, Run(input, _minify));
        Assert.Equal(expected, Run(input, _pretty4));
    }

    [Fact]
    public void Crlf_input_gives_lf_output_without_a_trailing_newline()
    {
        var output = Run("{\r\n  \"a\": 1\r\n}\r\n", _pretty2);

        Assert.Equal("{\n  \"a\": 1\n}", output);
    }

    [Fact]
    public void Empty_input_is_neither_output_nor_error()
    {
        var result = Format(" \n\t ", _minify);

        Assert.True(result.IsEmpty);
        Assert.Null(result.Sizes);
    }

    // ---------- fidelity ----------

    [Theory]
    [InlineData("89.0")]
    [InlineData("1874.50")]
    [InlineData("1e10")]
    [InlineData("-0")]
    [InlineData("12345678901234567890123")]
    [InlineData("1.5E-3")]
    public void Numbers_are_copied_as_written(string number)
    {
        Assert.Equal($"[{number},{number}]", Run($"[ {number} , {number} ]", _minify));
        Assert.Equal($"[\n  {number}\n]", Run($"[{number}]", _pretty2));
    }

    [Theory]
    [InlineData("""
        "Leave at reception\nRing twice"
        """)]
    [InlineData("""
        "She said \"hi\""
        """)]
    [InlineData("\"\\u00fc\"")]
    [InlineData("\"ü\"")]
    [InlineData("""
        "\/"
        """)]
    [InlineData("\"\\ud83d\\ude00\"")]
    [InlineData("\"😀 \\\\ \\t\"")]
    public void Strings_keep_their_escapes_exactly(string literal)
    {
        Assert.Equal($"{{\"s\":{literal}}}", Run($"{{ \"s\" : {literal} }}", _minify));
        Assert.Equal($"{{\n\t\"s\": {literal}\n}}", Run($"{{\"s\":{literal}}}", _prettyTab));
    }

    [Fact]
    public void Strings_with_structural_chars_are_not_touched()
    {
        const string input = """{ "a" : "{ [ , : ] } // not a comment /* */" }""";

        Assert.Equal("""{"a":"{ [ , : ] } // not a comment /* */"}""", Run(input, _minify));
        Assert.Equal("""{"a":"{ [ , : ] } // not a comment /* */"}""", Run(input, _minify with { StripJsonc = true }));
    }

    [Fact]
    public void A_byte_order_mark_is_dropped()
    {
        Assert.Equal("[1]", Run("\uFEFF[ 1 ]", _minify));
    }

    // ---------- round trip ----------

    [Fact]
    public void Minifying_the_pretty_sample_equals_minifying_the_sample()
    {
        var sample = MinifierSamples.Order;
        var min = Run(sample, _minify);

        foreach (var pretty in new[] { _pretty2, _pretty4, _prettyTab })
        {
            Assert.Equal(min, Run(Run(sample, pretty), _minify));
        }

        Assert.Equal(sample, Run(sample, _pretty4)); // the sample is already in the 4-space layout
    }

    [Fact]
    public void Random_documents_round_trip_and_keep_their_values()
    {
        // A seeded generator instead of a property-testing library: same documents every run, no new package.
        var random = new Random(1202);
        for (var n = 0; n < 300; n++)
        {
            var doc = RandomJson.Document(random);

            var min = Run(doc, _minify);
            var pretty = Run(doc, new JsonFormatOptions(JsonLayout.Pretty, (IndentStyle)random.Next(3)));

            Assert.Equal(min, Run(pretty, _minify));
            Assert.Equal(min, Run(min, _minify));
            Assert.DoesNotContain('\n', min);
            // The values are untouched: System.Text.Json sees the same document.
            using var expected = JsonDocument.Parse(doc);
            using var actual = JsonDocument.Parse(min);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement), doc);
            // And the output is exactly the input without its insignificant whitespace.
            Assert.Equal(RandomJson.StripWhitespace(doc), min);
        }
    }

    // ---------- sort keys ----------

    [Fact]
    public void Sort_keys_sorts_objects_recursively_and_leaves_arrays_alone()
    {
        const string input = """{"b":{"z":1,"a":2},"a":[3,1,{"y":0,"x":0}]}""";

        var output = Run(input, _minify with { SortKeys = true });

        Assert.Equal("""{"a":[3,1,{"x":0,"y":0}],"b":{"a":2,"z":1}}""", output);
    }

    [Fact]
    public void Sort_keys_pretty_prints_too()
    {
        var output = Run("""{"b":[],"a":{}}""", _pretty2 with { SortKeys = true });

        Assert.Equal("{\n  \"a\": {},\n  \"b\": []\n}", output);
    }

    [Fact]
    public void Sort_keys_is_stable_for_duplicate_keys()
    {
        Assert.Equal("""{"a":1,"b":2,"b":1,"b":3}""", Run("""{"b":2,"a":1,"b":1,"b":3}""", _minify with { SortKeys = true }));
    }

    [Fact]
    public void Sort_keys_compares_decoded_keys_but_writes_them_raw()
    {
        // "\u0062" is "b" and "\u0061" is "a": sorted by what they decode to, written as typed.
        const string input = """{"c":3,"\u0062":2,"\u0061":1}""";

        Assert.Equal("""{"\u0061":1,"\u0062":2,"c":3}""", Run(input, _minify with { SortKeys = true }));
    }

    [Fact]
    public void Sort_keys_is_ordinal()
    {
        Assert.Equal("""{"B":1,"a":2,"é":3}""", Run("""{"é":3,"a":2,"B":1}""", _minify with { SortKeys = true }));
    }

    [Fact]
    public void Sort_keys_keeps_values_as_written()
    {
        var output = Run("""{"z":89.0,"y":"\n","x":1E5}""", _minify with { SortKeys = true });

        Assert.Equal("""{"x":1E5,"y":"\n","z":89.0}""", output);
    }

    // ---------- JSONC ----------

    [Fact]
    public void Jsonc_input_fails_at_the_first_comment_and_reports_what_it_found()
    {
        var result = Format(MinifierSamples.AppSettingsJsonc, _minify);

        Assert.Null(result.Output);
        Assert.Equal(new TextPosition(3, 5), result.Error!.At);
        Assert.Equal("comment", result.Error.Code);
        Assert.Equal(new JsoncReport(2, 1), result.Jsonc);
        Assert.Equal("Invalid JSON — unexpected character '/' at line 3, column 5", MinifierText.ErrorTitle(result.Error));
        Assert.Equal("Unexpected '/' — line 3, column 5", MinifierText.ErrorInline(result.Error));
        Assert.Equal(
            "Comments aren’t allowed in JSON. This looks like JSONC (e.g. appsettings or tsconfig): 2 comments and 1 trailing comma found.",
            MinifierText.JsoncExplanation(result.Jsonc!));
    }

    [Fact]
    public void Strip_jsonc_drops_comments_and_trailing_commas_only()
    {
        var result = Format(MinifierSamples.AppSettingsJsonc, _minify with { StripJsonc = true });

        Assert.Null(result.Error);
        Assert.Equal(
            """{"Logging":{"LogLevel":{"Default":"Information"}},"ConnectionStrings":{"Orders":"Host=db-staging;Database=orders;Pooling=true"},"FeatureFlags":{"NewCheckout":true}}""",
            result.Output);
        Assert.Equal(new JsoncReport(2, 1), result.Jsonc);
        Assert.Equal("Removed 2 comments and 1 trailing comma — minified", MinifierText.StrippedToast(result.Jsonc!, JsonLayout.Minify));
    }

    [Fact]
    public void Strip_jsonc_handles_block_comments_everywhere()
    {
        const string input = "/* head */ { /* a */ \"a\" /* b */ : /* c */ [ 1 /* d */ , 2, /* e */ ] /* f */ , \"e\": [ /* only */ ] , } // tail";

        var result = Format(input, _pretty2 with { StripJsonc = true });

        Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"e\": []\n}", result.Output);
        Assert.Equal(new JsoncReport(9, 2), result.Jsonc);
    }

    [Fact]
    public void Strip_jsonc_with_sort_keys()
    {
        var result = Format("{ \"b\": 1, // x\n \"a\": [2,], }", _minify with { SortKeys = true, StripJsonc = true });

        Assert.Equal("""{"a":[2],"b":1}""", result.Output);
    }

    [Fact]
    public void Trailing_commas_alone_are_reported_as_such()
    {
        var result = Format("[1, 2,]", _minify);

        Assert.Equal(new JsoncReport(0, 1), result.Jsonc);
        Assert.StartsWith("Trailing commas aren’t allowed in JSON.", MinifierText.JsoncExplanation(result.Jsonc!));
        Assert.Equal("1 trailing comma", result.Jsonc!.Describe());
    }

    [Fact]
    public void Input_that_is_not_jsonc_either_gets_no_report()
    {
        var result = Format("{ // c\n \"a\": 1 \"b\": 2 }", _minify);

        Assert.Equal("comment", result.Error!.Code);
        Assert.Null(result.Jsonc);

        // Once stripping, the error that remains is the missing comma.
        var stripped = Format("{ // c\n \"a\": 1 \"b\": 2 }", _minify with { StripJsonc = true });
        Assert.Equal("expected-comma-or-brace", stripped.Error!.Code);
        Assert.Equal(new TextPosition(2, 9), stripped.Error.At);
    }

    // ---------- errors ----------

    [Theory]
    [InlineData("{\"a\": 1 \"b\": 2}")]
    [InlineData("[1, 2")]
    [InlineData("{'a': 1}")]
    [InlineData("[01]")]
    [InlineData("{\"a\": tru}")]
    [InlineData("\"abc")]
    [InlineData("[1] [2]")]
    [InlineData("{\n  \"a\": NaN\n}")]
    public void Errors_match_the_validator_parser(string input)
    {
        var expected = JsonSource.Parse(input, ct: Xunit.TestContext.Current.CancellationToken).Error;

        var result = Format(input, _minify);

        Assert.NotNull(expected);
        Assert.Equal(expected, result.Error);
        Assert.Null(result.Output);
        Assert.Null(result.Sizes);
    }

    [Fact]
    public void Error_title_uses_the_parser_message()
    {
        var error = Format("{\"a\": 1 \"b\": 2}", _minify).Error!;

        Assert.Equal("Invalid JSON — expected ',' or '}' after property value at line 1, column 9", MinifierText.ErrorTitle(error));
        Assert.Equal("Expected ',' or '}' after property value — line 1, column 9", MinifierText.ErrorInline(error));
    }

    // ---------- sizes ----------

    [Fact]
    public void Sizes_count_utf8_bytes_and_lines()
    {
        var result = Format("{\n  \"ü\": 1\n}", _minify);

        Assert.Equal(new SizeStats(InputBytes: 13, OutputBytes: 8, InputLines: 3, OutputLines: 1), result.Sizes);
    }

    [Fact]
    public void Sample_sizes_match_the_mockup()
    {
        var sizes = Format(MinifierSamples.Order, _minify).Sizes!;

        Assert.Equal("12.4 KB", MinifierText.FormatSize(sizes.InputBytes));
        Assert.Equal("7.1 KB", MinifierText.FormatSize(sizes.OutputBytes));
        Assert.Equal("−42.7%", MinifierText.FormatChange(sizes.ChangePercent));
        Assert.Equal("418 lines → 1 line", MinifierText.Lines(sizes));
        Assert.Equal(SizeChange.Smaller, MinifierText.Classify(sizes.ChangePercent));

        var four = Format(MinifierSamples.Order, _pretty4).Sizes!;
        Assert.Equal("±0.0%", MinifierText.FormatChange(four.ChangePercent));
        Assert.Equal("418 lines → 418 lines", MinifierText.Lines(four));
        Assert.Equal(SizeChange.Same, MinifierText.Classify(four.ChangePercent));
    }

    [Fact]
    public void Growing_output_is_flagged()
    {
        var sizes = Format("""{"a":[1,2]}""", _pretty4).Sizes!;

        Assert.StartsWith("+", MinifierText.FormatChange(sizes.ChangePercent));
        Assert.Equal(SizeChange.Larger, MinifierText.Classify(sizes.ChangePercent));
        Assert.Equal(100, MinifierText.OutputBarPercent(sizes));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(12_700, "12.4 KB")]
    [InlineData(54_840_116, "52.3 MB")]
    public void Sizes_are_shown_in_b_kb_or_mb(long bytes, string expected) =>
        Assert.Equal(expected, MinifierText.FormatSize(bytes));

    [Theory]
    [InlineData("\n", 2)]
    [InlineData("a\r\nb\rc", 3)]
    [InlineData("", 1)]
    public void Line_counts_match_the_editor(string text, int lines)
    {
        Assert.Equal(lines, JsonFormatter.CountLines(text));
        Assert.Equal(TextLines.Count(text), JsonFormatter.CountLines(text));
    }

    // ---------- names and labels ----------

    [Theory]
    [InlineData("a.json", JsonLayout.Minify, "a.min.json")]
    [InlineData("a", JsonLayout.Minify, "a.min.json")]
    [InlineData("a.jsonc", JsonLayout.Minify, "a.min.json")]
    [InlineData("a.min.json", JsonLayout.Minify, "a.min.json")]
    [InlineData("a.min.json", JsonLayout.Pretty, "a.pretty.json")]
    [InlineData("A.JSON", JsonLayout.Pretty, "A.pretty.json")]
    [InlineData("order-ord_9f2c41.json", JsonLayout.Minify, "order-ord_9f2c41.min.json")]
    [InlineData("", JsonLayout.Minify, "untitled.min.json")]
    public void Output_file_name(string input, JsonLayout layout, string expected) =>
        Assert.Equal(expected, JsonFormatter.OutputFileName(input, layout));

    [Fact]
    public void Labels_follow_the_options()
    {
        Assert.Equal("Minify", MinifierText.OptionsLabel(_minify));
        Assert.Equal("Pretty-print · 2 spaces", MinifierText.OptionsLabel(_pretty2));
        Assert.Equal("Pretty-print · tabs", MinifierText.OptionsLabel(_prettyTab));
        Assert.Equal("soft wrap · 1 line", MinifierText.OutputFoot(JsonLayout.Minify, IndentStyle.Tab, 1));
        Assert.Equal("4 spaces · 418 lines", MinifierText.OutputFoot(JsonLayout.Pretty, IndentStyle.FourSpaces, 418));
        Assert.Equal("Strip comments and pretty-print", MinifierText.StripButton(JsonLayout.Pretty));
    }

    [Fact]
    public void Saved_options_map_to_format_options_and_back()
    {
        var saved = new MinifierOptions("pretty", "tab", SortKeys: true);

        var options = saved.ToFormatOptions(stripJsonc: true);

        Assert.Equal(new JsonFormatOptions(JsonLayout.Pretty, IndentStyle.Tab, SortKeys: true, StripJsonc: true), options);
        Assert.Equal(saved, MinifierOptions.From(options));
        Assert.Equal(_minify, new MinifierOptions("junk", "junk").ToFormatOptions(stripJsonc: false));
        Assert.Equal("""{"mode":"pretty","indent":"tab","sortKeys":true}""", JsonSerializer.Serialize(saved));
        Assert.Equal("""{"text":"[]","fileName":"a.json","stripJsonc":false}""", JsonSerializer.Serialize(new MinifierInput("[]", "a.json")));
    }

    // ---------- performance ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_megabytes_minifies_quickly()
    {
        var sb = new StringBuilder("[\n");
        for (var i = 0; sb.Length < 10_000_000; i++)
        {
            sb.Append("  {\n    \"id\": ").Append(i).Append(",\n    \"name\": \"item ").Append(i).Append("\",\n    \"price\": 89.0\n  },\n");
        }

        sb.Length -= 2;
        sb.Append("\n]");
        var text = sb.ToString();
        PerfBudget.Within(TimeSpan.FromMilliseconds(200), "10 MB minify", () =>
        {
            var result = Format(text, _minify);
            Assert.NotNull(result.Output);
            return result.Elapsed;
        });
    }
}

/// <summary>Random JSON with random insignificant whitespace, for the round-trip test.</summary>
internal static class RandomJson
{
    private static readonly string[] _strings = ["", "a", "ü", "\\u00fc", "\\n", "\\\"q\\\"", "{ [ , : ] }", "😀", "\\ud83d\\ude00", "\\/", "tab\\t"];
    private static readonly string[] _numbers = ["0", "-0", "89.0", "1874.50", "1e10", "-1.5E-3", "12345678901234567890123"];
    private static readonly string[] _space = ["", " ", "  ", "\n", "\r\n", "\t", "\n    "];

    public static string Document(Random random)
    {
        var sb = new StringBuilder();
        Value(random, sb, 0);
        return Space(random) + sb + Space(random);
    }

    // Whitespace outside strings removed: what minify must produce.
    public static string StripWhitespace(string json)
    {
        var sb = new StringBuilder();
        var inString = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\')
                {
                    sb.Append(json[++i]);
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c is not (' ' or '\t' or '\n' or '\r'))
            {
                sb.Append(c);
                inString = c == '"';
            }
        }

        return sb.ToString();
    }

    private static string Space(Random random) => _space[random.Next(_space.Length)];

    private static void Value(Random random, StringBuilder sb, int depth)
    {
        var kind = depth > 4 ? random.Next(4) : random.Next(6);
        switch (kind)
        {
            case 0:
                sb.Append('"').Append(_strings[random.Next(_strings.Length)]).Append('"');
                break;
            case 1:
                sb.Append(_numbers[random.Next(_numbers.Length)]);
                break;
            case 2:
                sb.Append(random.Next(2) == 0 ? "true" : "false");
                break;
            case 3:
                sb.Append("null");
                break;
            case 4:
                sb.Append('[').Append(Space(random));
                var items = random.Next(4);
                for (var i = 0; i < items; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(Space(random)).Append(',').Append(Space(random));
                    }

                    Value(random, sb, depth + 1);
                }

                sb.Append(Space(random)).Append(']');
                break;
            default:
                sb.Append('{').Append(Space(random));
                var members = random.Next(4);
                for (var i = 0; i < members; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(Space(random)).Append(',').Append(Space(random));
                    }

                    sb.Append('"').Append(_strings[random.Next(_strings.Length)]).Append('"').Append(Space(random)).Append(':').Append(Space(random));
                    Value(random, sb, depth + 1);
                }

                sb.Append(Space(random)).Append('}');
                break;
        }
    }
}
