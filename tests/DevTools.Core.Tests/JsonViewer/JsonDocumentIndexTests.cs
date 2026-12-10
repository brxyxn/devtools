using System.Text;
using DevTools.Core.Json;
using DevTools.Core.JsonViewer;

namespace DevTools.Core.Tests.JsonViewer;

/// <summary>The v1.7.0 spec's index cases: build, keys and values as written, paths, search, errors, rows.</summary>
public class JsonDocumentIndexTests
{
    // The checked-in fixture: one order like the mockup's, plus keys that are not identifiers, an empty key, an
    // escaped key and a duplicate. 22 lines, 31 nodes, max depth 5.
    internal static readonly string Fixture = """
        {
          "orders": [
            {
              "id": "ord_9f2c41",
              "created_at": "2026-12-01T09:14:22Z",
              "customer": {
                "id": 48213,
                "email": "ana.ruiz@example.com",
                "marketing_opt_in": false,
                "phone": null
              },
              "items": [
                { "sku": "KB-104", "qty": 1, "unit_price": 89.0 },
                { "sku": "MN-270", "qty": 1, "unit_price": 1874.50 }
              ],
              "notes": "Leave at reception\nRing twice",
              "gift_message": "She said \"surprise!\"",
              "_links": { "self": { "href": "/v1/orders/ord_9f2c41" } }
            }
          ],
          "meta": { "billing_email": "billing@example.com", "first name": "Ana", "": 0, "a\u0062": true, "dup": 1, "dup": 2 }
        }
        """.ReplaceLineEndings("\n");

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    internal static JsonDocumentIndex Index(string text)
    {
        var result = JsonDocumentIndex.Build(text, Xunit.TestContext.Current.CancellationToken);
        Assert.Null(result.Error);
        return result.Index!;
    }

    internal static int Id(JsonDocumentIndex index, string path) => index.FindByPath(path) ?? throw new InvalidOperationException($"No node at {path}");

    // ---------- build ----------

    [Theory]
    [InlineData("42", JsonNodeKind.Number)]
    [InlineData("\"hi\"", JsonNodeKind.String)]
    [InlineData("true", JsonNodeKind.True)]
    [InlineData("null", JsonNodeKind.Null)]
    [InlineData("{}", JsonNodeKind.Object)]
    [InlineData("[]", JsonNodeKind.Array)]
    public void Scalar_and_empty_roots_are_one_node(string text, JsonNodeKind kind)
    {
        var index = Index(text);

        var root = Assert.Single(index.Nodes);
        Assert.Equal(kind, root.Kind);
        Assert.Equal((-1, 0, 0, -1), (root.Parent, root.Depth, root.ChildCount, root.Index));
        Assert.Equal(text, index.RawText(0));
        Assert.Equal(0, index.MaxDepth);
        Assert.Equal([0], VisibleRows.Compute(index, new HashSet<int>()));
    }

    [Fact]
    public void Empty_text_is_neither_a_tree_nor_an_error()
    {
        var result = JsonDocumentIndex.Build("  \n ", Ct);

        Assert.True(result.IsEmpty);
        Assert.Empty(result.Unclosed);
    }

    [Fact]
    public void The_fixture_has_known_counts_depth_lines_and_sizes()
    {
        var index = Index(Fixture);

        Assert.Equal(31, index.Nodes.Count);
        Assert.Equal(5, index.MaxDepth);
        Assert.Equal(22, index.Lines);
        Assert.Equal(Encoding.UTF8.GetByteCount(Fixture), index.SizeBytes);
        Assert.Equal(2, index.Nodes[0].ChildCount);
        Assert.Equal(1, index.Nodes[Id(index, "$.orders")].ChildCount);
        Assert.Equal(7, index.Nodes[Id(index, "$.orders[0]")].ChildCount);
        Assert.Equal(4, index.Nodes[Id(index, "$.orders[0].customer")].ChildCount);
        Assert.Equal(2, index.Nodes[Id(index, "$.orders[0].items")].ChildCount);
        Assert.Equal(6, index.Nodes[Id(index, "$.meta")].ChildCount);
        Assert.Equal(47, index.RawBytes(Id(index, "$.orders[0]._links")));
        Assert.Equal(52, index.RawBytes(Id(index, "$.orders[0].items[1]")));
        Assert.Equal(index.SizeBytes, index.RawBytes(0));
    }

    [Fact]
    public void Nodes_know_parent_depth_index_and_position()
    {
        var index = Index(Fixture);
        var email = index.Nodes[Id(index, "$.orders[0].customer.email")];

        Assert.Equal(Id(index, "$.orders[0].customer"), email.Parent);
        Assert.Equal(4, email.Depth);
        Assert.Equal(1, email.Index);
        Assert.Equal(new TextPosition(8, 18), email.At);
        Assert.Equal(1, index.Nodes[Id(index, "$.orders[0].items[1]")].Index);
    }

    [Fact]
    public void Byte_sizes_count_utf8_not_chars()
    {
        var index = Index("""{"city": ["Málaga", "👍"]}""");

        // [ "Málaga" (8 chars, 9 bytes), ", ", "👍" (4 bytes in quotes: 6) ] = 1 + 9 + 2 + 6 + 1
        Assert.Equal(19, index.RawBytes(Id(index, "$.city")));
    }

    // ---------- keys and values exactly as written ----------

    [Fact]
    public void Keys_are_shown_exactly_as_written_and_duplicates_keep_their_order()
    {
        var index = Index(Fixture);

        var order = index.Children(Id(index, "$.orders[0]")).Select(index.KeyOf);
        Assert.Equal(["id", "created_at", "customer", "items", "notes", "gift_message", "_links"], order);
        var meta = index.Children(Id(index, "$.meta")).Select(index.KeyOf);
        Assert.Equal(["billing_email", "first name", "", "ab", "dup", "dup"], meta);
        Assert.Equal("\"a\\u0062\"", index.RawKey(index.Children(Id(index, "$.meta")).ElementAt(3)));
        Assert.Equal(["1", "2"], index.Children(Id(index, "$.meta")).Skip(4).Select(index.RawText));
    }

    [Theory]
    [InlineData("$.orders[0].items[0].unit_price", "89.0")]
    [InlineData("$.orders[0].items[1].unit_price", "1874.50")]
    [InlineData("$.orders[0].notes", "\"Leave at reception\\nRing twice\"")]
    [InlineData("$.orders[0].gift_message", "\"She said \\\"surprise!\\\"\"")]
    public void Values_are_never_rewritten(string path, string source)
    {
        var index = Index(Fixture);

        Assert.Equal(source, index.RawText(Id(index, path)));
        Assert.Contains(source, Fixture, StringComparison.Ordinal);
    }

    // ---------- inspector text ----------

    [Theory]
    [InlineData("$.orders[0].customer.email", "string · 20 chars · 22 B")]
    [InlineData("$.orders[0].notes", "string · 29 chars · 32 B · contains \\n")]
    [InlineData("$.orders[0].gift_message", "string · 20 chars · 24 B · contains \\\"")]
    [InlineData("$.orders[0].customer.id", "number · integer")]
    [InlineData("$.orders[0].items[0].unit_price", "number · decimal (kept as 89.0)")]
    [InlineData("$.orders[0].items[1].unit_price", "number · decimal (kept as 1874.50)")]
    [InlineData("$.orders[0].customer.marketing_opt_in", "bool")]
    [InlineData("$.orders[0].customer.phone", "null")]
    [InlineData("$.orders[0].customer", "object · 4 keys")]
    [InlineData("$.orders[0].items", "array · 2 items")]
    [InlineData("$.orders", "array · 1 item")]
    public void Type_lines_follow_the_spec(string path, string line)
    {
        var index = Index(Fixture);

        Assert.Equal(line, JsonNodeDescriber.Describe(index, Id(index, path)).TypeLine);
    }

    [Fact]
    public void A_shortest_decimal_has_no_kept_note()
    {
        Assert.Equal("number · decimal", JsonNodeDescriber.NumberLine("34.5"));
        Assert.Equal("number · decimal (kept as 1e5)", JsonNodeDescriber.NumberLine("1e5"));
    }

    [Fact]
    public void An_emoji_with_a_skin_tone_counts_as_one_char()
    {
        Assert.Equal("string · 1 char · 10 B", JsonNodeDescriber.StringLine("\"👍🏽\""));
        Assert.Equal("string · 1 char · 8 B · contains \\u00e9", JsonNodeDescriber.StringLine("\"\\u00e9\""));
    }

    [Fact]
    public void Badges_carry_counts_for_containers()
    {
        var index = Index(Fixture);

        Assert.Equal("object {2}", JsonNodeDescriber.Describe(index, 0).TypeBadge);
        Assert.Equal("array [2]", JsonNodeDescriber.Describe(index, Id(index, "$.orders[0].items")).TypeBadge);
        Assert.Equal("string", JsonNodeDescriber.Describe(index, Id(index, "$.orders[0].id")).TypeBadge);
        Assert.Equal("bool", JsonNodeDescriber.Describe(index, Id(index, "$.meta.ab")).TypeBadge);
    }

    [Fact]
    public void Small_containers_are_pretty_printed_and_scalars_copy_their_source()
    {
        var index = Index(Fixture);

        var customer = JsonNodeDescriber.Describe(index, Id(index, "$.orders[0].customer"));
        var expected = """
            {
              "id": 48213,
              "email": "ana.ruiz@example.com",
              "marketing_opt_in": false,
              "phone": null
            }
            """.ReplaceLineEndings("\n");
        Assert.Equal(expected, customer.ValuePreview);
        Assert.Equal(expected, customer.CopyValue);
        var item = JsonNodeDescriber.Describe(index, Id(index, "$.orders[0].items[0]"));
        Assert.Contains("\"unit_price\": 89.0", item.CopyValue, StringComparison.Ordinal);
        var notes = JsonNodeDescriber.Describe(index, Id(index, "$.orders[0].notes"));
        Assert.Equal("\"Leave at reception\\nRing twice\"", notes.CopyValue);
    }

    [Fact]
    public void Large_containers_show_a_summary_but_copy_the_source()
    {
        var index = Index(ViewerSamples.Orders);
        var orders = Id(index, "$.orders");

        var details = JsonNodeDescriber.Describe(index, orders);

        Assert.Equal("array · 248 items", details.TypeLine);
        Assert.Equal("[ … 248 items ]", details.ValuePreview);
        Assert.Equal(index.RawText(orders), details.CopyValue);
        Assert.Equal("{ … 3 keys }", JsonNodeDescriber.Describe(index, 0).ValuePreview);
    }

    // ---------- paths ----------

    [Theory]
    [InlineData("$", PathStyle.JsonPath, "$")]
    [InlineData("$", PathStyle.JavaScript, "data")]
    [InlineData("$", PathStyle.Jq, ".")]
    [InlineData("$.orders[0].customer.email", PathStyle.JsonPath, "$.orders[0].customer.email")]
    [InlineData("$.orders[0].customer.email", PathStyle.JavaScript, "data.orders[0].customer.email")]
    [InlineData("$.orders[0].customer.email", PathStyle.Jq, ".orders[0].customer.email")]
    [InlineData("$.meta['first name']", PathStyle.JsonPath, "$.meta['first name']")]
    [InlineData("$.meta['first name']", PathStyle.JavaScript, "data.meta[\"first name\"]")]
    [InlineData("$.meta['first name']", PathStyle.Jq, ".meta[\"first name\"]")]
    [InlineData("$.meta['']", PathStyle.JsonPath, "$.meta['']")]
    [InlineData("$.meta['']", PathStyle.Jq, ".meta[\"\"]")]
    [InlineData("$.orders[0]._links", PathStyle.Jq, ".orders[0]._links")]
    public void Paths_in_three_styles(string path, PathStyle style, string expected)
    {
        var index = Index(Fixture);

        Assert.Equal(expected, JsonPathFormatter.Format(index, Id(index, path), style));
    }

    [Theory]
    [InlineData("""{"first name": 1}""", PathStyle.JsonPath, "$['first name']")]
    [InlineData("""{"first name": 1}""", PathStyle.JavaScript, "data[\"first name\"]")]
    [InlineData("""{"first name": 1}""", PathStyle.Jq, ".[\"first name\"]")]
    [InlineData("""{"say \"hi\"": 1}""", PathStyle.JsonPath, "$['say \"hi\"']")]
    [InlineData("""{"say \"hi\"": 1}""", PathStyle.JavaScript, "data[\"say \\\"hi\\\"\"]")]
    [InlineData("""{"say \"hi\"": 1}""", PathStyle.Jq, ".[\"say \\\"hi\\\"\"]")]
    [InlineData("""{"it's": 1}""", PathStyle.JsonPath, "$['it\\'s']")]
    [InlineData("""{"it's": 1}""", PathStyle.JavaScript, "data[\"it's\"]")]
    [InlineData("""{"$ref": 1}""", PathStyle.JavaScript, "data.$ref")]
    [InlineData("""{"$ref": 1}""", PathStyle.Jq, ".[\"$ref\"]")]
    [InlineData("""[[1]]""", PathStyle.JsonPath, "$[0][0]")]
    [InlineData("""[[1]]""", PathStyle.JavaScript, "data[0][0]")]
    [InlineData("""[[1]]""", PathStyle.Jq, ".[0][0]")]
    public void Paths_quote_keys_that_are_not_identifiers(string json, PathStyle style, string expected)
    {
        var index = Index(json);

        Assert.Equal(expected, JsonPathFormatter.Format(index, index.Nodes.Count - 1, style));
    }

    [Fact]
    public void FindByPath_and_NodeAt_round_trip_every_node()
    {
        var index = Index(Fixture);
        var secondDup = index.Children(Id(index, "$.meta")).Last();

        foreach (var node in index.Nodes)
        {
            var path = JsonPathFormatter.Format(index, node.Id, PathStyle.JsonPath);
            // Two members named "dup" share a path; it leads to the first.
            Assert.Equal(node.Id == secondDup ? secondDup - 1 : node.Id, index.FindByPath(path));
            Assert.Equal(node.Id, index.NodeAt(node.At));
        }

        Assert.Null(index.FindByPath("$.orders[1]"));
        Assert.Null(index.FindByPath("$.nope"));
        Assert.Null(index.FindByPath("orders"));
    }

    [Fact]
    public void NodeAt_counts_a_key_and_the_end_of_a_value_as_the_member()
    {
        var index = Index(Fixture);
        var email = Id(index, "$.orders[0].customer.email");

        Assert.Equal(email, index.NodeAt(new TextPosition(8, 9))); // on "email"
        Assert.Equal(email, index.NodeAt(new TextPosition(8, 40))); // right after the closing quote
        Assert.Equal(Id(index, "$.orders[0].customer"), index.NodeAt(new TextPosition(8, 2))); // indentation
        Assert.Equal(0, index.NodeAt(new TextPosition(1, 1)));
    }

    // ---------- search ----------

    [Fact]
    public void Search_scopes_keys_values_and_both()
    {
        var index = Index(Fixture);
        var email = Id(index, "$.orders[0].customer.email");
        var billing = Id(index, "$.meta.billing_email");

        Assert.Equal([email, billing], index.Search("email", SearchScope.KeysAndValues, Ct).MatchIds);
        Assert.Equal([email, billing], index.Search("email", SearchScope.Keys, Ct).MatchIds);
        Assert.Empty(index.Search("email", SearchScope.Values, Ct).MatchIds);
        Assert.Equal([email, billing], index.Search("example", SearchScope.Values, Ct).MatchIds);
        Assert.Empty(index.Search("example", SearchScope.Keys, Ct).MatchIds);
    }

    [Fact]
    public void Search_is_case_insensitive_and_counts_a_node_once()
    {
        var index = Index(Fixture);

        var ana = index.Search("ANA", SearchScope.KeysAndValues, Ct).MatchIds;

        Assert.Equal([Id(index, "$.orders[0].customer.email"), Id(index, "$.meta['first name']")], ana);
        // "id" is in the key and nowhere in the value; "ord_9f2c41" appears in the value only, but twice — one hit each.
        Assert.Equal([Id(index, "$.orders[0].id"), Id(index, "$.orders[0]._links.self.href")], index.Search("ord_9f2c41", SearchScope.Values, Ct).MatchIds);
    }

    [Fact]
    public void Search_matches_numbers_and_literals_on_source_and_strings_decoded()
    {
        var index = Index(Fixture);

        Assert.Equal([Id(index, "$.orders[0].items[0].unit_price")], index.Search("89.0", SearchScope.Values, Ct).MatchIds);
        Assert.Equal([Id(index, "$.orders[0].items[1].unit_price")], index.Search("1874.50", SearchScope.Values, Ct).MatchIds);
        Assert.Equal([Id(index, "$.meta.ab")], index.Search("true", SearchScope.Values, Ct).MatchIds);
        Assert.Equal([Id(index, "$.meta.ab")], index.Search("ab", SearchScope.Keys, Ct).MatchIds);
        // The source has \"surprise; the decoded value has "surprise.
        Assert.Equal([Id(index, "$.orders[0].gift_message")], index.Search("\"surprise", SearchScope.Values, Ct).MatchIds);
        Assert.Equal([Id(index, "$.orders[0].notes")], index.Search("reception\nring", SearchScope.Values, Ct).MatchIds);
        Assert.Empty(index.Search("", SearchScope.KeysAndValues, Ct).MatchIds);
    }

    [Fact]
    public void Matches_under_counts_per_ancestor()
    {
        var index = Index(Fixture);

        var result = index.Search("email", SearchScope.KeysAndValues, Ct);

        Assert.Equal(2, result.MatchesUnder[0]);
        Assert.Equal(1, result.MatchesUnder[Id(index, "$.orders")]);
        Assert.Equal(1, result.MatchesUnder[Id(index, "$.orders[0].customer")]);
        Assert.Equal(1, result.MatchesUnder[Id(index, "$.meta")]);
        Assert.False(result.MatchesUnder.ContainsKey(Id(index, "$.orders[0].items")));
    }

    [Fact]
    public void The_sample_has_249_email_matches()
    {
        var index = Index(ViewerSamples.Orders);

        var result = index.Search("email", SearchScope.KeysAndValues, Ct);

        Assert.Equal(249, result.MatchIds.Count);
        Assert.Equal("$.orders[1].customer.email", JsonPathFormatter.Format(index, result.MatchIds[1], PathStyle.JsonPath));
        Assert.Equal("$.meta.billing_email", JsonPathFormatter.Format(index, result.MatchIds[^1], PathStyle.JsonPath));
        Assert.Equal(1, result.MatchesUnder[Id(index, "$.orders[1]")]);
    }

    // ---------- errors ----------

    [Fact]
    public void A_truncated_file_lists_the_brackets_still_open()
    {
        var full = ViewerSamples.Orders;
        var lastOrder = full.LastIndexOf("\n    {\n", StringComparison.Ordinal) + 1;
        var cut = full.LastIndexOf("      \"notes\"", StringComparison.Ordinal);
        var text = full[..cut];

        var result = JsonDocumentIndex.Build(text, Ct);

        Assert.Null(result.Index);
        Assert.Equal("unexpected-end", result.Error!.Code);
        Assert.True(result.LooksTruncated);
        Assert.Equal(
            [new OpenBracket('{', new TextPosition(1, 1)), new OpenBracket('[', new TextPosition(2, 13)), new OpenBracket('{', new TextPosition(TextLines.PositionAt(full, lastOrder).Line, 5))],
            result.Unclosed);
        Assert.Equal(result.Error.At, JsonSource.Parse(text, ct: Ct).Error!.At);
    }

    [Theory]
    [InlineData("""{"a": 1,}""")]
    [InlineData("""{"a": 1 "b": 2}""")]
    [InlineData("""[1, 2""")]
    [InlineData("""{'a': 1}""")]
    public void Other_syntax_errors_match_the_validator(string text)
    {
        var result = JsonDocumentIndex.Build(text, Ct);
        var validator = JsonSource.Parse(text, ct: Ct).Error!;

        Assert.Equal(validator, result.Error);
        Assert.Equal(text == "[1, 2", result.LooksTruncated);
    }

    [Fact]
    public void Brackets_inside_strings_do_not_count_as_open()
    {
        var result = JsonDocumentIndex.Build("{\"a\": \"[{\\\"\", \"b\": [", Ct);

        Assert.Equal([new OpenBracket('{', new TextPosition(1, 1)), new OpenBracket('[', new TextPosition(1, 20))], result.Unclosed);
    }

    [Fact]
    public void Error_wording_follows_the_spec()
    {
        var text = "[\n  {\n    \"a\": 1\n  }\n";
        var result = JsonDocumentIndex.Build(text, Ct);

        Assert.Equal("Can’t build the tree: unexpected end of input — line 5, column 1", ViewerText.ErrorTitle(result.Error!));
        Assert.Equal("1 bracket is still open: [ from line 1, column 1. The file looks truncated (download cut off at 21 B?).",
            ViewerText.ErrorDetail(result, Encoding.UTF8.GetByteCount(text)));
        Assert.Equal("Unexpected end of input — line 5, column 1. Expected ',' or ']'", ViewerText.InlineError(result.Error!));

        var big = new JsonSyntaxError(new TextPosition(4812, 1), "unexpected-end", "Unexpected end of input. Expected ',' or ']'", null);
        Assert.Equal("Can’t build the tree: unexpected end of input — line 4,812, column 1", ViewerText.ErrorTitle(big));
        var two = new JsonTreeBuildResult(null, big, [new('[', new(2, 13)), new('{', new(4790, 5))], true, TimeSpan.Zero);
        Assert.Equal("2 brackets are still open: [ from line 2, column 13 and { from line 4,790, column 5. The file looks truncated (download cut off at 180 KB?).",
            ViewerText.ErrorDetail(two, 180 * 1024));
    }

    // ---------- visible rows ----------

    [Fact]
    public void Visible_rows_with_nothing_everything_or_one_subtree_expanded()
    {
        var index = Index(Fixture);
        var orders = Id(index, "$.orders");
        var meta = Id(index, "$.meta");

        Assert.Equal([0], VisibleRows.Compute(index, new HashSet<int>()));
        Assert.Equal(Enumerable.Range(0, index.Nodes.Count), VisibleRows.Compute(index, VisibleRows.All(index)));
        Assert.Equal([0, orders, orders + 1, meta], VisibleRows.Compute(index, new HashSet<int> { 0, orders }));
        Assert.Equal([0, orders, meta], VisibleRows.Compute(index, new HashSet<int> { 0, Id(index, "$.orders[0]") }));
    }

    [Fact]
    public void Initial_expansion_opens_two_levels_but_not_huge_containers()
    {
        var index = Index(ViewerSamples.Orders);

        var expanded = VisibleRows.InitialExpansion(index);

        Assert.Contains(0, expanded);
        Assert.DoesNotContain(Id(index, "$.orders"), expanded); // 248 items
        Assert.Contains(Id(index, "$.page"), expanded);
        Assert.Contains(Id(index, "$.meta"), expanded);
        Assert.Equal(["$", "orders", "page", "size", "next_cursor", "has_more", "meta", "request_id", "billing_email"],
            VisibleRows.Compute(index, expanded).Select(id => id == 0 ? "$" : index.KeyOf(id)));
    }

    [Fact]
    public void Expand_all_on_a_large_document_lists_every_node()
    {
        var text = Big(1_000_000);
        var index = Index(text);

        var rows = VisibleRows.Compute(index, VisibleRows.All(index));

        Assert.Equal(index.Nodes.Count, rows.Count);
        Assert.True(index.Nodes.Count > 50_000);
    }

    // ---------- row text ----------

    [Fact]
    public void Row_text_highlights_escapes_and_search_hits()
    {
        var segments = RowText.Segments("\"Leave at reception\\nRing twice\"", escapes: true, query: "ring");

        Assert.Equal(
            [
                new RowSegment("\"Leave at reception", SegmentStyle.Plain),
                new RowSegment("\\n", SegmentStyle.Escape),
                new RowSegment("Ring", SegmentStyle.Mark),
                new RowSegment(" twice\"", SegmentStyle.Plain),
            ],
            segments);
        Assert.Equal([new RowSegment("billing_", SegmentStyle.Plain), new RowSegment("email", SegmentStyle.Mark)],
            RowText.Segments("billing_email", escapes: false, query: "EMAIL"));
        Assert.Equal(201, RowText.Clip(new string('x', 500)).Length);
    }

    // ---------- performance (wall clock; CI skips these) ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_megabytes_builds_quickly_and_searches_in_under_50_ms()
    {
        var text = Big(10_000_000);
        JsonDocumentIndex? index = null;
        PerfBudget.Within(TimeSpan.FromMilliseconds(500), "10 MB index build", () => index = JsonDocumentIndex.Build(text, Ct).Index!);
        index!.Search("warm", SearchScope.KeysAndValues, Ct); // builds the search index

        PerfBudget.Within(TimeSpan.FromMilliseconds(50), "10 MB search", () => index.Search("item 4242", SearchScope.KeysAndValues, Ct).Elapsed);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void Search_time_grows_linearly()
    {
        var small = Index(Big(1_000_000));
        var large = Index(Big(4_000_000));
        small.Search("warm", SearchScope.KeysAndValues, Ct);
        large.Search("warm", SearchScope.KeysAndValues, Ct);

        var t1 = Enumerable.Range(0, 5).Min(_ => small.Search("e", SearchScope.KeysAndValues, Ct).Elapsed);
        var t4 = Enumerable.Range(0, 5).Min(_ => large.Search("e", SearchScope.KeysAndValues, Ct).Elapsed);

        Assert.True(t4.TotalMilliseconds / Math.Max(t1.TotalMilliseconds, 0.01) < 6, $"1 MB {t1.TotalMilliseconds} ms, 4 MB {t4.TotalMilliseconds} ms");
    }

    internal static string Big(int size)
    {
        var sb = new StringBuilder("[\n");
        for (var i = 0; sb.Length < size; i++)
        {
            sb.Append("  {\n    \"id\": ").Append(i).Append(",\n    \"name\": \"item ").Append(i)
                .Append("\",\n    \"email\": \"user").Append(i).Append("@example.com\",\n    \"price\": 89.0,\n    \"tags\": [\"a\", \"b\"]\n  },\n");
        }

        sb.Length -= 2;
        sb.Append("\n]");
        return sb.ToString();
    }
}
