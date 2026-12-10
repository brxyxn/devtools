using DevTools.Core.Diff;

namespace DevTools.Core.Tests.Diff;

/// <summary>JSON-aware mode: comparison by value, key and array order, number formats, parse errors.</summary>
public class JsonDiffTests
{
    private static readonly JsonDiffOptions _default = new();

    private static JsonDiffResult.Ok Ok(string left, string right, JsonDiffOptions? o = null) =>
        Assert.IsType<JsonDiffResult.Ok>(JsonDiff.Compute(left, right, o ?? _default, TestContext.Current.CancellationToken));

    private static string Describe(JsonChange c) => $"{DiffLabels.Sign(c.Kind)} {c.Path} {c.Before} → {c.After}";

    [Fact]
    public void Sample_lists_the_mockup_changes_by_path()
    {
        var ok = Ok(DiffSamples.Left, DiffSamples.Right);

        Assert.Equal(
            [
                "~ $.Logging.LogLevel.Default \"Information\" → \"Warning\"",
                "~ $.ConnectionStrings.Orders \"Data Source=orders.db\" → \"Server=sql-staging.internal;Database=orders\"",
                "~ $.Checkout.TimeoutSeconds 30 → 45",
                "− $.Checkout.UseLegacyTax true → ",
                "+ $.Checkout.CircuitBreaker  → { FailureThreshold: 5, BreakSeconds: 30 }",
            ],
            ok.Changes.Select(Describe));
        Assert.Equal(0, ok.ReorderedKeys);
    }

    [Fact]
    public void Changes_point_at_their_lines_in_the_normalised_text()
    {
        var ok = Ok(DiffSamples.Left, DiffSamples.Right);
        var leftLines = ok.LeftNormalized.Split('\n');
        var rightLines = ok.RightNormalized.Split('\n');

        var timeout = ok.Changes.Single(c => c.Path == "$.Checkout.TimeoutSeconds");
        Assert.Equal("    \"TimeoutSeconds\": 30,", leftLines[timeout.LeftLine - 1]);
        Assert.Equal("    \"TimeoutSeconds\": 45", rightLines[timeout.RightLine - 1]);

        var added = ok.Changes.Single(c => c.Kind == JsonChangeKind.Added);
        Assert.Equal("    \"CircuitBreaker\": {", rightLines[added.RightLine - 1]);
        Assert.Equal("  \"Checkout\": {", leftLines[added.LeftLine - 1]); // not on the left: its parent's line
    }

    [Fact]
    public void Key_reorder_is_ignored_and_counted()
    {
        var ok = Ok("""{"a": 1, "b": 2, "c": {"x": true, "y": false}}""", """{"c": {"y": false, "x": true}, "b": 2, "a": 1}""");

        Assert.Empty(ok.Changes);
        Assert.Equal(3, ok.ReorderedKeys);
        Assert.Equal(ok.LeftNormalized, ok.RightNormalized);
        Assert.Equal("parsed values · formatting and key order ignored (3 reordered keys hidden)", DiffLabels.JsonSubtitle(_default, ok.ReorderedKeys));
    }

    [Fact]
    public void Key_reorder_is_a_change_when_key_order_matters()
    {
        var ok = Ok("""{"a": 1, "b": 2}""", """{"b": 2, "a": 1}""", new JsonDiffOptions(IgnoreKeyOrder: false));

        var change = Assert.Single(ok.Changes);
        Assert.Equal((JsonChangeKind.Reordered, "$", "a, b", "b, a"), (change.Kind, change.Path, change.Before, change.After));
        Assert.NotEqual(ok.LeftNormalized, ok.RightNormalized);
    }

    [Fact]
    public void Array_order_matters_by_default()
    {
        var ok = Ok("""{"tags": ["red", "green", "blue"]}""", """{"tags": ["blue", "red", "green"]}""");

        Assert.Equal(
            ["~ $.tags[0] \"red\" → \"blue\"", "~ $.tags[1] \"green\" → \"red\"", "~ $.tags[2] \"blue\" → \"green\""],
            ok.Changes.Select(Describe));
    }

    [Fact]
    public void Array_order_can_be_ignored()
    {
        var o = new JsonDiffOptions(IgnoreArrayOrder: true);

        var same = Ok("""{"tags": ["red", "green", "blue"]}""", """{"tags": ["blue", "red", "green"]}""", o);
        Assert.Empty(same.Changes);
        Assert.Equal(same.LeftNormalized, same.RightNormalized);

        var changed = Ok("""[1, 2, 2, {"id": 7}]""", """[{"id": 7}, 2, 3, 1]""", o);
        Assert.Equal(["− $[2] 2 → ", "+ $[2] → 3"], changed.Changes.Select(Describe).Select(s => s.Replace("  ", " ")));
    }

    [Theory]
    [InlineData("1.0", "1")]
    [InlineData("1e3", "1000")]
    [InlineData("0.50", "0.5")]
    [InlineData("-0", "0")]
    [InlineData("1E-2", "0.01")]
    [InlineData("1e400", "1e400")]
    public void Number_formats_are_compared_by_value(string left, string right)
    {
        var ok = Ok($$"""{"n": {{left}}}""", $$"""{"n": {{right}}}""");

        Assert.Empty(ok.Changes);
    }

    [Fact]
    public void Different_numbers_are_a_change() =>
        Assert.Equal(["~ $.n 1.5 → 1.25"], Ok("""{"n": 1.50}""", """{"n": 1.25}""").Changes.Select(Describe));

    [Fact]
    public void String_escapes_are_compared_by_value()
    {
        Assert.Empty(Ok("""{"name": "Jürgen", "ab": 1}""", """{"name": "Jürgen", "ab": 1}""").Changes);
    }

    [Fact]
    public void Type_changes_and_nulls_are_modifications()
    {
        var ok = Ok("""{"a": "1", "b": null, "c": [1]}""", """{"a": 1, "b": {}, "c": {"0": 1}}""");

        Assert.Equal(["~ $.a \"1\" → 1", "~ $.b null → {}", "~ $.c [1 item] → { 0: 1 }"], ok.Changes.Select(Describe));
    }

    [Fact]
    public void Comments_and_trailing_commas_are_accepted()
    {
        var ok = Ok("""
            {
              // local settings
              "Port": 5000,
            }
            """, """{"Port": 5001}""");

        Assert.Equal(["~ $.Port 5000 → 5001"], ok.Changes.Select(Describe));
    }

    [Fact]
    public void Parse_error_reports_the_side_line_and_column()
    {
        var right = DiffSamples.Right.Replace("\"Server=sql-staging.internal;Database=orders\"", "\"Server=sql-staging.internal;Database=orders");

        var invalid = Assert.IsType<JsonDiffResult.Invalid>(JsonDiff.Compute(DiffSamples.Left, right, _default, TestContext.Current.CancellationToken));

        Assert.Equal(DiffSide.Right, invalid.Side);
        Assert.Equal(9, invalid.Error.At.Line);
        Assert.Equal(15, invalid.Error.At.Column);
        Assert.StartsWith("Right side isn’t valid JSON — line 9, column 15", DiffLabels.InvalidTitle(invalid.Side, invalid.Error));
        Assert.EndsWith(". JSON-aware mode is paused; showing a plain text diff until it parses.", DiffLabels.InvalidDetail(invalid.Error));
    }

    [Fact]
    public void Left_errors_win_and_empty_sides_are_invalid()
    {
        var left = Assert.IsType<JsonDiffResult.Invalid>(JsonDiff.Compute("{", "", _default, TestContext.Current.CancellationToken));
        Assert.Equal(DiffSide.Left, left.Side);

        var empty = Assert.IsType<JsonDiffResult.Invalid>(JsonDiff.Compute("{}", "  ", _default, TestContext.Current.CancellationToken));
        Assert.Equal(DiffSide.Right, empty.Side);
        Assert.Equal("Right side is empty", DiffLabels.InvalidTitle(empty.Side, empty.Error));
    }

    [Fact]
    public void Normalised_text_uses_two_spaces_and_sorted_keys()
    {
        var ok = Ok("""{"b":[1,{"d":1,"c":2}],"a":{}}""", "{}");

        Assert.Equal("""
            {
              "a": {},
              "b": [
                1,
                {
                  "c": 2,
                  "d": 1
                }
              ]
            }

            """.ReplaceLineEndings("\n"), ok.LeftNormalized);
    }
}
