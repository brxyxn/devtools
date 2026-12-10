using DevTools.Core.Json;
using DevTools.Core.JsonValidator;
// DEV NOTE: the namespace DevTools.Core.JsonValidator and the class JsonValidator share a name, so `JsonValidator.X`
// inside this namespace is ambiguous. A using alias picks the type — TS's `import { JsonValidator as V }`.
using V = DevTools.Core.JsonValidator.JsonValidator;

namespace DevTools.Core.Tests.JsonValidator;

public class JsonValidatorTests
{
    private static JsonValidationResult Validate(string text, string? schema) =>
        V.Validate(text, schema, TestContext.Current.CancellationToken);

    [Fact]
    public void The_fixed_mockup_sample_is_valid_with_its_stats()
    {
        var result = Validate(ValidatorSamples.OrderFixed, schema: null);

        Assert.True(result.IsValidJson);
        Assert.Empty(result.Problems);
        Assert.Equal(31, result.Stats!.Keys);
        Assert.Equal(3, result.Stats.MaxDepth);
        Assert.Equal(1, result.Stats.Arrays);
        Assert.Equal(3, result.Stats.ArrayItems);
        Assert.Equal(29, result.Stats.Lines);
        Assert.Null(result.PassesSchema);
    }

    [Fact]
    public void Missing_comma_in_the_sample_is_found_at_14_5_with_hint_and_fix()
    {
        var result = Validate(ValidatorSamples.Order, schema: null);

        Assert.False(result.IsValidJson);
        var problem = Assert.Single(result.Problems);
        Assert.Equal((14, 5), (problem.Line, problem.Column));
        Assert.Equal("Expected ',' or '}' after property value", problem.Message);
        Assert.Equal("Line 13 ends without a comma after \"EUR\".", problem.Hint);
        Assert.Equal("Expected ',' or '}' after property value — line 14, column 5", problem.Inline);
        Assert.Equal(8, problem.Length); // "status" with its quotes

        var fix = V.SuggestFix(ValidatorSamples.Order, result.Syntax!);
        Assert.Equal(new QuickFix("Insert missing ','", new TextPosition(13, 22), ","), fix);
    }

    [Fact]
    public void No_quick_fix_for_other_errors()
    {
        var result = Validate("[1,]", schema: null);

        Assert.Null(V.SuggestFix("[1,]", result.Syntax!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public void Empty_input_has_no_problems(string text)
    {
        var result = Validate(text, schema: null);

        Assert.True(result.IsEmpty);
        Assert.False(result.IsValidJson);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void An_nginx_502_page_is_recognised_as_html()
    {
        const string page = """
            <!DOCTYPE html>
            <html><head><title>502 Bad Gateway</title></head>
            <body><center><h1>502 Bad Gateway</h1></center>
            <hr><center>nginx/1.25.3</center>
            </body></html>
            """;

        var result = Validate(page, schema: null);

        Assert.Equal("html", result.Sniffed);
        Assert.Equal("This is HTML, not JSON", result.Sniff!.Title);
        Assert.Equal("Looks like a proxy error page (502 Bad Gateway from nginx) was copied instead of the API response.", result.Sniff.Hint);
        var problem = Assert.Single(result.Problems);
        Assert.Equal("Unexpected '<'. Expected '{', '[' or a value", problem.Message);
        Assert.Equal((1, 1), (problem.Line, problem.Column));
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><a/>", "xml")]
    [InlineData("<p>hi</p>", "html")]
    [InlineData("name=ana&age=3", "form")]
    [InlineData("{\"a\" 1}", null)]
    public void Other_content_is_sniffed(string text, string? kind) =>
        Assert.Equal(kind, Validate(text, schema: null).Sniffed);

    [Fact]
    public void Schema_violations_have_paths_messages_and_locations()
    {
        var result = Validate(ValidatorSamples.OrderFixed, ValidatorSamples.OrderSchema);

        Assert.True(result.IsValidJson);
        Assert.False(result.PassesSchema);
        Assert.Equal("draft 2020-12", result.Schema!.Draft);
        Assert.Equal(2, result.SchemaViolationCount);
        Assert.Collection(result.Problems,
            p =>
            {
                Assert.Equal("$.items[2].price", p.Path);
                Assert.Equal("expected number, got string (\"56.50\")", p.Message);
                Assert.Equal("Schema: expected number, got string", p.Inline);
                Assert.Equal((20, 45), (p.Line, p.Column));
                Assert.Equal(ProblemSeverity.Warning, p.Severity);
            },
            p =>
            {
                Assert.Equal("$.shipping.address", p.Path);
                Assert.Equal("missing required property \"country\"", p.Message);
                Assert.Equal("Schema: missing required \"country\"", p.Inline);
                Assert.Equal((25, 16), (p.Line, p.Column));
            });
    }

    [Fact]
    public void Passing_schema_reports_passes()
    {
        var json = ValidatorSamples.OrderFixed.Replace("\"56.50\"", "56.50").Replace("\"28013\" }", "\"28013\", \"country\": \"ES\" }");

        var result = Validate(json, ValidatorSamples.OrderSchema);

        Assert.True(result.PassesSchema);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void Schema_checks_wait_until_the_json_parses()
    {
        var result = Validate(ValidatorSamples.Order, ValidatorSamples.OrderSchema);

        Assert.Null(result.PassesSchema);
        Assert.Equal(ProblemSeverity.Error, Assert.Single(result.Problems).Severity);
    }

    [Fact]
    public void Invalid_schema_text_reports_a_schema_error_and_no_violations()
    {
        var result = Validate("{}", "{\n  \"type\": \"object\"\n  \"required\": []\n}");

        Assert.Null(result.PassesSchema);
        Assert.Empty(result.Problems);
        Assert.Equal("Schema is not valid: Expected ',' or '}' after property value — line 3, column 3", result.Schema!.Error);
    }

    [Fact]
    public void A_schema_with_a_bad_keyword_is_reported()
    {
        var result = Validate("{}", "{\"type\": 5}");

        Assert.StartsWith("Schema is not valid:", result.Schema!.Error);
        Assert.Null(result.PassesSchema);
    }

    [Fact]
    public void Remote_refs_are_not_fetched()
    {
        var result = Validate("1", "{\"$ref\": \"https://example.com/order.json\"}");

        Assert.Equal("Remote $ref not supported: https://example.com/order.json", result.Schema!.Error);
    }

    [Fact]
    public void Additional_properties_point_at_the_object()
    {
        var result = Validate("{\n  \"a\": 1,\n  \"b\": 2\n}", "{\"properties\": {\"a\": {}}, \"additionalProperties\": false}");

        var problem = Assert.Single(result.Problems);
        Assert.Equal("property \"b\" is not allowed", problem.Message);
        Assert.Equal((1, 1), (problem.Line, problem.Column));
    }

    [Theory]
    [InlineData("https://json-schema.org/draft/2020-12/schema", "draft 2020-12")]
    [InlineData("https://json-schema.org/draft/2019-09/schema", "draft 2019-09")]
    [InlineData("http://json-schema.org/draft-07/schema#", "draft-07")]
    [InlineData("http://json-schema.org/draft-06/schema#", "draft-06")]
    public void Drafts_are_detected_from_dollar_schema(string uri, string draft) =>
        Assert.Equal(draft, JsonSchemaLoader.Inspect($"{{\"$schema\": \"{uri}\"}}").Draft);

    [Fact]
    public void Draft_04_is_refused_with_a_reason() =>
        Assert.Contains("draft-04", JsonSchemaLoader.Inspect("{\"$schema\": \"http://json-schema.org/draft-04/schema#\"}").Error);

    [Fact]
    public void FormatProblems_writes_file_line_col_message()
    {
        var problems = new[]
        {
            new JsonProblem(14, 5, "Expected ',' or '}' after property value", null, ProblemSeverity.Error, null),
            new JsonProblem(20, 45, "expected number, got string (\"56.50\")", "$.items[2].price", ProblemSeverity.Warning, null),
        };

        Assert.Equal(
            "orders-9f2c41.json:14:5 Expected ',' or '}' after property value\n" +
            "orders-9f2c41.json:20:45 $.items[2].price expected number, got string (\"56.50\")",
            V.FormatProblems(problems, "orders-9f2c41.json"));
    }
}
