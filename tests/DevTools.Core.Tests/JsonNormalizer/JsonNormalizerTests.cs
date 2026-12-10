using System.Globalization;
using System.Text.RegularExpressions;
using DevTools.Core.Json;
using DevTools.Core.JsonNormalizer;

namespace DevTools.Core.Tests.JsonNormalizer;

/// <summary>The v1.3.0 spec's cases: word splitting, case conversion, the sample, collisions, fidelity, sort, errors.</summary>
public partial class JsonNormalizerTests
{
    private static readonly NormalizeOptions _snake = new();

    private static NormalizeResult Normalize(string text, NormalizeOptions? options = null) =>
        JsonKeyNormalizer.Normalize(text, options ?? _snake, Xunit.TestContext.Current.CancellationToken);

    private static string Run(string text, NormalizeOptions? options = null)
    {
        var result = Normalize(text, options);
        Assert.Null(result.Error);
        return result.Output!;
    }

    // ---------- words ----------

    [Theory]
    [InlineData("userID", new[] { "user", "ID" })]
    [InlineData("HTTPSRedirect", new[] { "HTTPS", "Redirect" })]
    [InlineData("IPAllowList", new[] { "IP", "Allow", "List" })]
    [InlineData("avatarURL", new[] { "avatar", "URL" })]
    [InlineData("lastLoginAt", new[] { "last", "Login", "At" })]
    [InlineData("user_id", new[] { "user", "id" })]
    [InlineData("first-name", new[] { "first", "name" })]
    [InlineData("first name", new[] { "first", "name" })]
    [InlineData("address2Line", new[] { "address2", "Line" })]
    [InlineData("sha256Hash", new[] { "sha256", "Hash" })]
    [InlineData("_links", new[] { "links" })]
    [InlineData("$schema", new[] { "schema" })]
    [InlineData("ABC", new[] { "ABC" })]
    [InlineData("a", new[] { "a" })]
    [InlineData("", new string[0])]
    [InlineData("123", new[] { "123" })]
    [InlineData("ÄpfelZähler", new[] { "Äpfel", "Zähler" })]
    public void SplitWords_finds_the_spec_boundaries(string key, string[] words) =>
        Assert.Equal(words, KeyCaseConverter.SplitWords(key));

    // key | Pascal, camel, snake as words | Pascal, camel, snake with acronyms preserved
    [Theory]
    [InlineData("userID", "UserId", "userId", "user_id", "UserID", "userID", "user_ID")]
    [InlineData("HTTPSRedirect", "HttpsRedirect", "httpsRedirect", "https_redirect", "HTTPSRedirect", "httpsRedirect", "HTTPS_redirect")]
    [InlineData("IPAllowList", "IpAllowList", "ipAllowList", "ip_allow_list", "IPAllowList", "ipAllowList", "IP_allow_list")]
    [InlineData("avatarURL", "AvatarUrl", "avatarUrl", "avatar_url", "AvatarURL", "avatarURL", "avatar_URL")]
    [InlineData("lastLoginAt", "LastLoginAt", "lastLoginAt", "last_login_at", "LastLoginAt", "lastLoginAt", "last_login_at")]
    [InlineData("user_id", "UserId", "userId", "user_id", "UserId", "userId", "user_id")]
    [InlineData("first-name", "FirstName", "firstName", "first_name", "FirstName", "firstName", "first_name")]
    [InlineData("first name", "FirstName", "firstName", "first_name", "FirstName", "firstName", "first_name")]
    [InlineData("address2Line", "Address2Line", "address2Line", "address2_line", "Address2Line", "address2Line", "address2_line")]
    [InlineData("sha256Hash", "Sha256Hash", "sha256Hash", "sha256_hash", "Sha256Hash", "sha256Hash", "sha256_hash")]
    [InlineData("_links", "_Links", "_links", "_links", "_Links", "_links", "_links")]
    [InlineData("$schema", "$Schema", "$schema", "$schema", "$Schema", "$schema", "$schema")]
    [InlineData("ABC", "Abc", "abc", "abc", "ABC", "abc", "ABC")]
    [InlineData("a", "A", "a", "a", "A", "a", "a")]
    [InlineData("", "", "", "", "", "", "")]
    [InlineData("123", "123", "123", "123", "123", "123", "123")]
    [InlineData("ÄpfelZähler", "ÄpfelZähler", "äpfelZähler", "äpfel_zähler", "ÄpfelZähler", "äpfelZähler", "äpfel_zähler")]
    public void Convert_gives_each_case_and_acronym_style(string key, string pascal, string camel, string snake,
        string pascalPreserved, string camelPreserved, string snakePreserved)
    {
        Assert.Equal(pascal, KeyCaseConverter.Convert(key, KeyCase.Pascal, AcronymStyle.AsWords));
        Assert.Equal(camel, KeyCaseConverter.Convert(key, KeyCase.Camel, AcronymStyle.AsWords));
        Assert.Equal(snake, KeyCaseConverter.Convert(key, KeyCase.Snake, AcronymStyle.AsWords));
        Assert.Equal(pascalPreserved, KeyCaseConverter.Convert(key, KeyCase.Pascal, AcronymStyle.Preserve));
        Assert.Equal(camelPreserved, KeyCaseConverter.Convert(key, KeyCase.Camel, AcronymStyle.Preserve));
        Assert.Equal(snakePreserved, KeyCaseConverter.Convert(key, KeyCase.Snake, AcronymStyle.Preserve));
    }

    [Fact]
    public void Convert_ignores_the_current_culture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            // Turkish: "i".ToUpper() is "İ" (dotted) and "I".ToLower() is "ı" (dotless) in the current culture.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("Id", KeyCaseConverter.Convert("id", KeyCase.Pascal, AcronymStyle.AsWords));
            Assert.Equal("userId", KeyCaseConverter.Convert("USER_ID", KeyCase.Camel, AcronymStyle.AsWords));
            Assert.Equal("ip_allow_list", KeyCaseConverter.Convert("IPAllowList", KeyCase.Snake, AcronymStyle.AsWords));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    // ---------- the sample ----------

    [Fact]
    public void Sample_in_snake_case_matches_the_mockup()
    {
        var result = Normalize(NormalizerSamples.UsersExport);

        Assert.Null(result.Error);
        Assert.Equal(38, result.Renames.Count);
        Assert.Equal(17, result.AlreadyInCase);
        Assert.True(result.MixedCase);
        var collision = Assert.Single(result.Collisions);
        Assert.Equal("$.Users[0].profile", collision.ObjectPath);
        Assert.Equal(["user_id", "userId"], collision.InputKeys);
        Assert.Equal("user_id", collision.Target);
        Assert.Equal(["user_id", "user_id_2"], collision.OutputKeys);
        Assert.Equal(10, collision.OutputAt.Line);

        var lines = result.Output!.Split('\n');
        Assert.Equal(
        [
            "{",
            "  \"request_id\": \"req_01JE6Y\",",
            "  \"https_redirect\": true,",
            "  \"users\": [",
            "    {",
            "      \"user_id\": 48213,",
            "      \"display_name\": \"Ana Ruiz\",",
            "      \"profile\": {",
            "        \"user_id\": \"u-48213\",",
            "        \"user_id_2\": \"legacy-0091\",",
            "        \"avatar_url\": \"https://cdn.example.com/a/48213.png\",",
            "        \"last_login_at\": \"2026-12-01T09:14:22Z\"",
            "      },",
            "      \"email_notifications\": { \"order_shipped\": true, \"weekly_digest\": false },",
            "      \"ip_allow_list\": [\"10.0.0.0/8\"]",
            "    },",
        ], lines[..16]);
        Assert.Equal(["  ],", "  \"metadata\": { \"note\": \"camelCase values stay camelCase\" }", "}"], lines[^3..]);
        Assert.Equal(NormalizerSamples.UsersExport.Split('\n').Length, lines.Length);

        var rename = result.Renames.Single(r => r.IsCollision);
        Assert.Equal(new KeyRename("$.Users[0].profile", "userId", "user_id_2", new TextPosition(10, 9), new TextPosition(10, 9), true), rename);
        Assert.Equal(new KeyRename("$", "requestID", "request_id", new TextPosition(2, 3), new TextPosition(2, 3), false), result.Renames[0]);
        // Listed in input order: the profile's keys (lines 10-12) come before IPAllowList (line 15).
        Assert.Equal(result.Renames.OrderBy(r => r.InputAt.Line).ThenBy(r => r.InputAt.Column), result.Renames);
        Assert.Equal(["userID", "displayName", "userId", "avatarURL", "lastLoginAt", "emailNotifications"], result.Renames.Skip(3).Take(6).Select(r => r.Before));
        // After a key that grew, the next key on the same line moves right in the output.
        var shipped = result.Renames.First(r => r.Before == "weeklyDigest");
        Assert.Equal(new TextPosition(14, 53), shipped.InputAt);
        Assert.Equal(new TextPosition(14, 55), shipped.OutputAt);
        Assert.Equal("\"weekly_digest\"", lines[13].Substring(shipped.OutputAt.Column - 1, 15));
    }

    [Fact]
    public void Sample_in_camel_case_with_preserved_acronyms()
    {
        var output = Run(NormalizerSamples.UsersExport, new NormalizeOptions(KeyCase.Camel, Acronyms: AcronymStyle.Preserve));

        Assert.Contains("\"requestID\": \"req_01JE6Y\"", output);
        Assert.Contains("\"httpsRedirect\": true", output);
        Assert.Contains("\"ipAllowList\":", output);
        Assert.Contains("\"avatarURL\":", output);
        Assert.Contains("\"userID\": 48213", output);
        // In camelCase, profile's "user_id" (first) becomes "userId", so the input's "userId" gets the suffix.
        Assert.Contains("\"userId\": \"u-48213\",\n        \"userId2\": \"legacy-0091\"", output);
    }

    // ---------- collisions ----------

    private const string Pair = """{"user_id":1,"userId":2}""";

    [Fact]
    public void KeepFirst_suffixes_the_second()
    {
        var result = Normalize(Pair);
        Assert.Equal("""{"user_id":1,"user_id_2":2}""", result.Output);
        Assert.Equal(["user_id", "user_id_2"], Assert.Single(result.Collisions).OutputKeys);
        Assert.Equal(1, result.AlreadyInCase);
    }

    [Fact]
    public void KeepSecond_suffixes_the_first()
    {
        var result = Normalize(Pair, _snake with { Collisions = CollisionRule.KeepSecond });
        Assert.Equal("""{"user_id_2":1,"user_id":2}""", result.Output);
        Assert.Equal(2, result.Renames.Count);
        Assert.True(result.Renames.Single(r => r.Before == "user_id").IsCollision);
        Assert.False(result.Renames.Single(r => r.Before == "userId").IsCollision);
        Assert.Equal(new TextPosition(1, 2), result.Collisions[0].OutputAt);
    }

    [Fact]
    public void LeaveUnrenamed_keeps_both_names()
    {
        var result = Normalize(Pair, _snake with { Collisions = CollisionRule.LeaveUnrenamed });
        Assert.Equal(Pair, result.Output);
        Assert.Empty(result.Renames);
        Assert.Equal(["user_id", "userId"], result.Collisions[0].OutputKeys);
        Assert.Equal(new TextPosition(1, 14), result.Collisions[0].OutputAt);
    }

    [Fact]
    public void Fail_returns_the_collisions_and_no_output()
    {
        var result = Normalize("""{"a":{"user_id":1,"userId":2},"fooBar":3}""", _snake with { Collisions = CollisionRule.Fail });
        Assert.Null(result.Output);
        Assert.Null(result.Error);
        Assert.True(result.IsStopped);
        Assert.Equal("$.a", Assert.Single(result.Collisions).ObjectPath);
        Assert.Equal("foo_bar", Assert.Single(result.Renames).After);
    }

    [Fact]
    public void Three_way_collision_counts_up()
    {
        var output = Run("""{"user_id":1,"userId":2,"UserID":3}""");
        Assert.Equal("""{"user_id":1,"user_id_2":2,"user_id_3":3}""", output);
    }

    [Fact]
    public void A_suffix_that_is_already_taken_is_skipped()
    {
        var output = Run("""{"user_id":1,"userId":2,"user_id_2":3}""");
        Assert.Equal("""{"user_id":1,"user_id_3":2,"user_id_2":3}""", output);
    }

    [Fact]
    public void Camel_case_suffix_has_no_separator()
    {
        var output = Run("""{"userId":1,"user_id":2}""", _snake with { Case = KeyCase.Camel });
        Assert.Equal("""{"userId":1,"userId2":2}""", output);
    }

    [Fact]
    public void Identical_duplicate_keys_are_not_a_collision()
    {
        var result = Normalize("""{"fooBar":1,"fooBar":2}""");
        Assert.Equal("""{"foo_bar":1,"foo_bar":2}""", result.Output);
        Assert.Empty(result.Collisions);
        Assert.Equal(2, result.Renames.Count);
    }

    // ---------- recursion ----------

    [Fact]
    public void Recursive_off_renames_the_top_level_only()
    {
        var output = Run("""{"fooBar":{"innerKey":[{"deepKey":1}]}}""", _snake with { Recursive = false });
        Assert.Equal("""{"foo_bar":{"innerKey":[{"deepKey":1}]}}""", output);
    }

    [Fact]
    public void Recursive_off_renames_objects_directly_in_a_root_array()
    {
        var result = Normalize("""[{"fooBar":{"innerKey":1}},[{"nestedKey":2}],3]""", _snake with { Recursive = false });
        Assert.Equal("""[{"foo_bar":{"innerKey":1}},[{"nestedKey":2}],3]""", result.Output);
        Assert.Equal("$[0]", Assert.Single(result.Renames).Path);
    }

    [Fact]
    public void Paths_use_input_names_and_bracket_quote_non_identifiers()
    {
        var result = Normalize("""{"first name":{"lastName":1},"list":[{"aB":1}]}""");
        Assert.Equal(["$", "$['first name']", "$.list[0]"], result.Renames.Select(r => r.Path));
    }

    // ---------- fidelity ----------

    [GeneratedRegex("""
        "(?:[^"\\]|\\.)*"(?=\s*:)
        """)]
    private static partial Regex KeyToken();

    [Fact]
    public void Without_sort_only_key_tokens_change()
    {
        const string input = "{\r\n\t\"noteText\" : \"line\\nbreak and \\\"quotes\\\" and camelCase\",\r\n\t\"priceEUR\":89.0,  \"nameUTF\": \"Müller ü\",\r\n\t\"itemList\": [3, 1, 2, {\"innerKey\": 1e5}]\r\n}";

        var output = Run(input);

        Assert.Equal(KeyToken().Replace(input, "K"), KeyToken().Replace(output, "K"));
        Assert.Contains("\"line\\nbreak and \\\"quotes\\\" and camelCase\"", output);
        Assert.Contains("89.0", output);
        Assert.Contains("[3, 1, 2, {\"inner_key\": 1e5}]", output);
        Assert.Contains("\"price_eur\":89.0", output);
    }

    [Fact]
    public void Escaped_keys_are_decoded_before_converting_and_unrenamed_keys_keep_their_bytes()
    {
        // Built with Escape() so the source shows which backslashes are JSON escapes: userID is userID.
        var input = $$"""{"user{{Escape("u0049")}}D":1,"plain{{Escape("u005f")}}key":2,"say{{Escape("\"")}}Hi{{Escape("\"")}}":3}""";

        var output = Run(input);

        Assert.Equal($$"""{"user_id":1,"plain{{Escape("u005f")}}key":2,"say{{Escape("\"")}}hi{{Escape("\"")}}":3}""", output);

        static string Escape(string s) => "\\" + s;
    }

    [Fact]
    public void Renamed_keys_escape_only_quotes_backslashes_and_control_chars()
    {
        Assert.Equal("\"a\\\"b\\\\c\\n\\u0001é\"", JsonKeyNormalizer.QuoteKey("a\"b\\c\n\u0001é"));
    }

    // ---------- sort keys ----------

    [Fact]
    public void Sort_keys_sorts_by_the_new_key_and_keeps_arrays()
    {
        var result = Normalize("{\n    \"zebra\": [3, 1, 2],\n    \"Apple\": {\"yB\": 1, \"xA\": 2},\n    \"Banana\": 1\n}", _snake with { SortKeys = true });

        Assert.Equal("{\n    \"apple\": {\n        \"x_a\": 2,\n        \"y_b\": 1\n    },\n    \"banana\": 1,\n    \"zebra\": [\n        3,\n        1,\n        2\n    ]\n}",
            result.Output);
        Assert.Equal(new TextPosition(2, 5), result.Renames.Single(r => r.Before == "Apple").OutputAt);
        Assert.Equal(new TextPosition(4, 9), result.Renames.Single(r => r.Before == "yB").OutputAt);
        Assert.Equal(new TextPosition(6, 5), result.Renames.Single(r => r.Before == "Banana").OutputAt);
    }

    [Fact]
    public void Sort_keeps_duplicate_keys_in_input_order()
    {
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1,\n  \"b\": 3\n}", Run("""{"b":1,"A":2,"b":3}""", _snake with { SortKeys = true }));
    }

    // ---------- errors, CSV, names ----------

    [Fact]
    public void Invalid_input_reports_the_mockup_position()
    {
        var result = Normalize(NormalizerSamples.UsersExportBroken);

        Assert.Null(result.Output);
        Assert.Equal(new TextPosition(13, 7), result.Error!.At);
        Assert.Equal("trailing-comma", result.Error.Code);
        Assert.Equal("Input is not valid JSON — line 13, column 7", NormalizerText.ErrorTitle(result.Error));
        Assert.Equal("Trailing comma: expected a property name after ',' on line 12. The output below is the last valid result and won’t update until the input parses.",
            NormalizerText.ErrorExplanation(result.Error, NormalizerSamples.UsersExportBroken));
    }

    [Fact]
    public void Empty_input_is_empty()
    {
        Assert.True(Normalize("  \n ").IsEmpty);
    }

    [Fact]
    public void Rename_map_csv_quotes_commas_and_quotes()
    {
        var csv = JsonKeyNormalizer.RenameMapCsv(
        [
            new KeyRename("$", "a,b", "a_b", default, default, false),
            new KeyRename("$['x\"y']", "fooBar", "foo_bar_2", default, default, true),
        ]);

        Assert.Equal("path,before,after,collision\r\n$,\"a,b\",a_b,false\r\n\"$['x\"\"y']\",fooBar,foo_bar_2,true\r\n", csv);
    }

    [Theory]
    [InlineData("users-export.json", KeyCase.Snake, "users-export.snake.json")]
    [InlineData("users-export.snake.json", KeyCase.Camel, "users-export.camel.json")]
    [InlineData("data.jsonc", KeyCase.Pascal, "data.pascal.json")]
    [InlineData("notes.txt", KeyCase.Snake, "notes.snake.json")]
    [InlineData("", KeyCase.Snake, "untitled.snake.json")]
    public void Output_file_name_adds_the_case(string input, KeyCase target, string expected) =>
        Assert.Equal(expected, JsonKeyNormalizer.OutputFileName(input, target));

    // ---------- wording ----------

    [Fact]
    public void Collision_text_follows_the_rule()
    {
        var keepFirst = Normalize(Pair).Collisions[0];
        Assert.Equal("\"user_id\" and \"userId\" both map to \"user_id\". Kept the first, renamed the second to \"user_id_2\". No values were lost.",
            NormalizerText.CollisionText(keepFirst, CollisionRule.KeepFirst));
        var keepSecond = Normalize(Pair, _snake with { Collisions = CollisionRule.KeepSecond }).Collisions[0];
        Assert.Equal("\"user_id\" and \"userId\" both map to \"user_id\". Kept the second, renamed the first to \"user_id_2\". No values were lost.",
            NormalizerText.CollisionText(keepSecond, CollisionRule.KeepSecond));
        var leave = Normalize(Pair, _snake with { Collisions = CollisionRule.LeaveUnrenamed }).Collisions[0];
        Assert.Equal("\"user_id\" and \"userId\" both map to \"user_id\". Left both keys unrenamed. Output is mixed case.",
            NormalizerText.CollisionText(leave, CollisionRule.LeaveUnrenamed));

        var three = Normalize("""{"user_id":1,"userId":2,"UserID":3}""").Collisions[0];
        Assert.Equal("\"user_id\", \"userId\" and \"UserID\" all map to \"user_id\". Kept the first, renamed the others to \"user_id_2\" and \"user_id_3\". No values were lost.",
            NormalizerText.CollisionText(three, CollisionRule.KeepFirst));

        Assert.Equal("1 key collision at $.Users[0].profile", NormalizerText.CollisionTitle(Normalize(NormalizerSamples.UsersExport).Collisions, stopped: false));
        Assert.Equal("Stopped: 2 key collisions — first at $", NormalizerText.CollisionTitle(Normalize("""{"aB":1,"a_b":2,"x":{"cD":1,"c_d":2}}""").Collisions, stopped: true));
    }

    [Fact]
    public void Options_label_names_every_option()
    {
        Assert.Equal("snake_case · recursive · acronyms as words", NormalizerText.OptionsLabel(new NormalizeOptions()));
        Assert.Equal("camelCase · top level only · acronyms preserved · sorted",
            NormalizerText.OptionsLabel(new NormalizeOptions(KeyCase.Camel, false, AcronymStyle.Preserve, true)));
    }

    // ---------- performance ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_megabytes_normalizes_quickly()
    {
        var sb = new System.Text.StringBuilder("[\n");
        for (var i = 0; sb.Length < 10_000_000; i++)
        {
            sb.Append("  {\n    \"userID\": ").Append(i).Append(",\n    \"displayName\": \"user ").Append(i)
              .Append("\",\n    \"profile\": { \"avatarURL\": \"https://cdn.example.com/a.png\", \"score\": 89.0 }\n  },\n");
        }

        sb.Length -= 2;
        sb.Append("\n]");
        var text = sb.ToString();
        // The first runs include JIT tiering, which a user typing in the editor only pays once: see PerfBudget.
        PerfBudget.Within(TimeSpan.FromMilliseconds(300), "10 MB normalize", () =>
        {
            var result = Normalize(text);
            Assert.NotNull(result.Output);
            Assert.True(result.Renames.Count > 100_000);
            return result.Elapsed;
        });
    }

    [Fact]
    public void Saved_options_round_trip()
    {
        var options = new NormalizeOptions(KeyCase.Pascal, false, AcronymStyle.Preserve, true, CollisionRule.LeaveUnrenamed);
        var saved = NormalizerOptions.From(options);
        Assert.Equal(new NormalizerOptions("pascal", false, "preserve", true, "leaveUnrenamed"), saved);
        Assert.Equal(options, saved.ToNormalizeOptions());
        Assert.Equal(new NormalizeOptions(), new NormalizerOptions("nonsense", Collisions: "?").ToNormalizeOptions());
    }
}
