using System.Text.RegularExpressions;
using DevTools.Core.RegexChecker;
// System.Text.RegularExpressions has its own (abstract) RegexRunner, the base of compiled engines: say which one.
using RegexRunner = DevTools.Core.RegexChecker.RegexRunner;

namespace DevTools.Core.Tests.RegexChecker;

/// <summary>The v1.6.0 spec's Core cases: matches, groups, options, replace, errors, timeout, C# and CSV output.</summary>
public class RegexRunnerTests
{
    private static readonly TimeSpan _250ms = TimeSpan.FromMilliseconds(250);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RegexRunResult.Ok Ok(string pattern, string input, RegexOptions options = RegexOptions.None, string? replacement = null, int max = 10_000) =>
        Assert.IsType<RegexRunResult.Ok>(RegexRunner.Run(new RegexRequest(pattern, input, options, _250ms, replacement, max), Ct));

    private static RegexRunResult.SyntaxError Syntax(string pattern, RegexOptions options = RegexOptions.None) =>
        Assert.IsType<RegexRunResult.SyntaxError>(RegexRunner.Run(new RegexRequest(pattern, "x", options, _250ms), Ct));

    // ---------- the mockup sample ----------

    [Fact]
    public void Sample_text_is_244_chars_with_LF_line_ends()
    {
        Assert.Equal(244, RegexSamples.Text.Length);
        Assert.DoesNotContain('\r', RegexSamples.Text);
    }

    [Fact]
    public void Sample_gives_five_matches_with_named_groups_key_1_and_num_2()
    {
        var ok = Ok(RegexSamples.Pattern, RegexSamples.Text);

        Assert.Equal([8, 53, 134, 185, 203], ok.Matches.Select(m => m.Index));
        Assert.Equal([8, 6, 8, 8, 7], ok.Matches.Select(m => m.Length));
        Assert.Equal(5, ok.TotalMatches);
        Assert.Equal([new GroupInfo(1, "key", true), new GroupInfo(2, "num", true)], ok.Groups);
        Assert.Equal(new CaptureInfo(8, 3, "PAY"), ok.Matches[0].Groups[0]);
        Assert.Equal(new CaptureInfo(12, 4, "1423"), ok.Matches[0].Groups[1]);
        Assert.Null(ok.Replaced);
    }

    [Fact]
    public void CRLF_line_ends_count_as_two_chars_as_in_dotnet()
    {
        var crlf = RegexSamples.Text.ReplaceLineEndings("\r\n");

        var ok = Ok(RegexSamples.Pattern, crlf);

        Assert.Equal([8, 54, 137, 188, 207], ok.Matches.Select(m => m.Index));
    }

    [Fact]
    public void Replacement_substitutes_numbers_and_names_and_reports_five_spans()
    {
        var ok = Ok(RegexSamples.Pattern, RegexSamples.Text, replacement: RegexSamples.Replacement);

        var lines = ok.Replaced!.Split('\n');
        Assert.Equal("a3f9c21 [PAY-1423](https://jira.acme.dev/browse/PAY-1423) Fix flaky checkout E2E test", lines[0]);
        Assert.Equal("c41e9aa chore: bump Npgsql to 9.0.2", lines[2]);
        Assert.Equal(5, ok.ReplacedSpans.Count);
        Assert.All(ok.ReplacedSpans, s => Assert.StartsWith("[", ok.Replaced.Substring(s.Start, s.Length), StringComparison.Ordinal));
        Assert.Equal("[PAY-1423](https://jira.acme.dev/browse/PAY-1423)", ok.Replaced.Substring(ok.ReplacedSpans[0].Start, ok.ReplacedSpans[0].Length));
        Assert.Equal("[WEB-907](https://jira.acme.dev/browse/WEB-907)", ok.Replaced.Substring(ok.ReplacedSpans[4].Start, ok.ReplacedSpans[4].Length));
        Assert.Equal(Regex.Replace(RegexSamples.Text, RegexSamples.Pattern, RegexSamples.Replacement), ok.Replaced);
    }

    [Theory]
    [InlineData("$$", "$")]
    [InlineData("<$&>", "<b>")]
    [InlineData("$`", "a")]
    [InlineData("$'", "c")]
    [InlineData("$+", "b")]
    [InlineData("$_", "abc")]
    public void Every_substitution_works_as_in_Regex_Replace(string replacement, string inserted)
    {
        var ok = Ok("(b)", "abc", replacement: replacement);

        Assert.Equal("a" + inserted + "c", ok.Replaced);
        Assert.Equal((1, inserted.Length), ok.ReplacedSpans.Single());
    }

    // ---------- groups and options ----------

    [Fact]
    public void Unnamed_groups_are_numbered_before_named_ones()
    {
        var ok = Ok("(a)(?<x>b)(c)", "abc");

        Assert.Equal([new GroupInfo(1, "1", false), new GroupInfo(2, "2", false), new GroupInfo(3, "x", true)], ok.Groups);
        Assert.Equal(["a", "c", "b"], ok.Matches[0].Groups.Select(g => g!.Value));
    }

    [Fact]
    public void ExplicitCapture_keeps_only_named_groups()
    {
        var ok = Ok("(a)(?<x>b)", "ab", RegexOptions.ExplicitCapture);

        Assert.Equal([new GroupInfo(1, "x", true)], ok.Groups);
    }

    [Fact]
    public void A_group_that_does_not_take_part_is_null()
    {
        var ok = Ok("a(b)?", "a");

        Assert.Null(ok.Matches[0].Groups[0]);
    }

    [Fact]
    public void IgnoreCase_matches_other_case()
    {
        Assert.Empty(Ok("abc", "ABC").Matches);
        Assert.Single(Ok("abc", "ABC", RegexOptions.IgnoreCase).Matches);
    }

    [Fact]
    public void Multiline_anchors_at_each_line()
    {
        const string text = "one\ntwo\nthree";
        Assert.Empty(Ok(@"^\w+$", text).Matches);
        Assert.Equal(3, Ok(@"^\w+$", text, RegexOptions.Multiline).Matches.Count);
    }

    [Fact]
    public void Singleline_lets_dot_match_a_newline()
    {
        Assert.Empty(Ok("a.b", "a\nb").Matches);
        Assert.Single(Ok("a.b", "a\nb", RegexOptions.Singleline).Matches);
    }

    [Fact]
    public void IgnorePatternWhitespace_ignores_spaces_and_comments()
    {
        var ok = Ok("a b # c", "ab", RegexOptions.IgnorePatternWhitespace);

        Assert.Equal("ab", ok.Matches.Single().Value);
    }

    [Fact]
    public void RightToLeft_returns_matches_in_reverse_and_replaces_left_to_right()
    {
        var ok = Ok(@"\d", "1a2b3", RegexOptions.RightToLeft, replacement: "<$&>");

        Assert.Equal(["3", "2", "1"], ok.Matches.Select(m => m.Value));
        Assert.Equal("<1>a<2>b<3>", ok.Replaced);
        Assert.Equal([0, 4, 8], ok.ReplacedSpans.Select(s => s.Start));
    }

    [Fact]
    public void Lookbehind_and_backreferences_work_on_the_backtracking_engine()
    {
        Assert.Equal("42", Ok(@"(?<=\$)\d+", "costs $42").Matches.Single().Value);
        Assert.Equal("aa", Ok(@"(\w)\1", "xaay").Matches.Single().Value);
    }

    // ---------- syntax errors ----------

    [Fact]
    public void An_unterminated_named_group_points_at_its_opening_paren()
    {
        var error = Syntax(@"^\d+(?<name>[a-z]+");

        Assert.Equal(4, error.Position);
        Assert.Equal("(?<name>".Length, error.Length);
        Assert.Equal(RegexParseError.InsufficientClosingParentheses, error.Code);
        Assert.Equal("Unterminated (?<name> group at position 4 — add a closing ).", error.Message);
    }

    [Fact]
    public void An_unterminated_plain_group_names_the_innermost_open_paren()
    {
        var error = Syntax("(a(b)(c");

        Assert.Equal(5, error.Position);
        Assert.Equal("Unterminated ( group at position 5 — add a closing ).", error.Message);
    }

    [Fact]
    public void Other_errors_use_the_engine_message_and_offset()
    {
        var error = Syntax("[a-");
        var engine = Assert.Throws<RegexParseException>(() => new Regex("[a-"));

        Assert.Equal(engine.Offset, error.Position);
        Assert.Equal(engine.Error, error.Code);
        Assert.EndsWith($" at position {engine.Offset}.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Invalid pattern", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parens_inside_classes_escapes_and_comments_do_not_count_as_groups()
    {
        var error = Syntax(@"[(]\((?#(comment)(x");

        Assert.Equal(17, error.Position);
    }

    [Fact]
    public void A_pattern_over_the_limit_is_not_run()
    {
        var error = Syntax(new string('a', RegexRunner.MaxPatternLength + 1));

        Assert.Equal(RegexRunner.MaxPatternLength, error.Position);
        Assert.Equal("The pattern is longer than 10,000 characters.", error.Message);
    }

    // ---------- timeout guard and NonBacktracking ----------

    [Fact]
    public void Catastrophic_pattern_times_out_and_names_the_nested_quantifier()
    {
        var result = RegexRunner.Run(new RegexRequest(RegexSamples.CatastrophicPattern, RegexSamples.CatastrophicText, RegexOptions.None,
            TimeSpan.FromMilliseconds(100)), Ct);

        var timedOut = Assert.IsType<RegexRunResult.TimedOut>(result);
        Assert.Equal(TimeSpan.FromMilliseconds(100), timedOut.Timeout);
        Assert.Equal(new BacktrackingHint(1, 5, "(a+)+", "(?>a+)+", "a+"), timedOut.Hint);
    }

    [Fact]
    public void NonBacktracking_runs_the_catastrophic_pattern_without_timing_out()
    {
        var ok = Assert.IsType<RegexRunResult.Ok>(RegexRunner.Run(new RegexRequest(RegexSamples.CatastrophicPattern, RegexSamples.CatastrophicText,
            RegexOptions.NonBacktracking, TimeSpan.FromSeconds(5)), Ct));

        Assert.Empty(ok.Matches);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void NonBacktracking_is_fast_on_the_catastrophic_pattern()
    {
        PerfBudget.Within(TimeSpan.FromMilliseconds(200), "NonBacktracking catastrophic pattern",
            () => Ok(RegexSamples.CatastrophicPattern, RegexSamples.CatastrophicText, RegexOptions.NonBacktracking));
    }

    [Fact]
    public void NonBacktracking_refuses_backreferences_as_a_syntax_error()
    {
        var error = Syntax(@"(a)\1", RegexOptions.NonBacktracking);

        Assert.Null(error.Code);
        Assert.Contains("NonBacktracking", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonBacktracking_with_RightToLeft_is_a_syntax_error()
    {
        var error = Syntax("a", RegexOptions.NonBacktracking | RegexOptions.RightToLeft);

        Assert.Contains("NonBacktracking", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cancelled_run_stops()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => RegexRunner.Run(new RegexRequest("a", "aaa", RegexOptions.None, _250ms), cts.Token));
    }

    // ---------- many matches ----------

    [Fact]
    public void Only_the_first_ten_thousand_matches_are_listed_but_all_are_counted_and_replaced()
    {
        var text = new string('a', 100_000);

        var ok = Ok("a", text, replacement: "b");

        Assert.Equal(10_000, ok.Matches.Count);
        Assert.Equal(100_000, ok.TotalMatches);
        Assert.Equal(new string('b', 100_000), ok.Replaced);
        Assert.Equal(100_000, ok.ReplacedSpans.Count);
    }

    // ---------- nested quantifier hint ----------

    [Theory]
    [InlineData("^(a+)+$", "(a+)+", "(?>a+)+", "a+")]
    [InlineData("(x*)*", "(x*)*", "(?>x*)*", "x*")]
    [InlineData("(x+)*y", "(x+)*", "(?>x+)*", "x*")]
    [InlineData(@"(\d*)+", @"(\d*)+", @"(?>\d*)+", @"\d*")]
    [InlineData("([a-z]{2,})+", "([a-z]{2,})+", "(?>[a-z]{2,})+", "[a-z]{2,}")]
    [InlineData("(?:a+){3,}", "(?:a+){3,}", "(?>a+){3,}", "a{3,}")]
    [InlineData("(?<w>.+)+", "(?<w>.+)+", "(?>.+)+", ".+")]
    [InlineData("(a{2,})*", "(a{2,})*", "(?>a{2,})*", null)]
    public void Nested_quantifiers_are_found_with_both_rewrites(string pattern, string fragment, string atomic, string? simplified)
    {
        var hint = RegexRunner.FindNestedQuantifier(pattern);

        Assert.NotNull(hint);
        Assert.Equal(fragment, hint.Fragment);
        Assert.Equal(fragment, pattern.Substring(hint.Start, hint.Length));
        Assert.Equal(atomic, hint.AtomicRewrite);
        Assert.Equal(simplified, hint.Simplified);
    }

    [Theory]
    [InlineData("(a+)")]
    [InlineData("(ab+)+")]
    [InlineData(@"(a\+)+")]
    [InlineData("(?>a+)+")]
    [InlineData("(?=a+)+")]
    [InlineData("(a|b+)+")]
    [InlineData("(a{2})+")]
    [InlineData("[(a+)+]")]
    public void Safe_or_unrelated_patterns_give_no_hint(string pattern) => Assert.Null(RegexRunner.FindNestedQuantifier(pattern));

    [Fact]
    public void The_first_nested_quantifier_is_named()
    {
        var hint = RegexRunner.FindNestedQuantifier("x(b*)*y(a+)+");

        Assert.Equal("(b*)*", hint!.Fragment);
    }

    // ---------- C# and CSV ----------

    [Fact]
    public void ToCSharp_doubles_quotes_and_joins_the_options()
    {
        Assert.Equal("new Regex(@\"say \"\"hi\"\"\", RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromMilliseconds(250))",
            RegexRunner.ToCSharp("say \"hi\"", RegexOptions.IgnoreCase | RegexOptions.Multiline, _250ms));
        Assert.Equal("new Regex(@\"a\", RegexOptions.None, TimeSpan.FromSeconds(1))", RegexRunner.ToCSharp("a", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("new Regex(@\"a\", RegexOptions.None, TimeSpan.FromSeconds(5))", RegexRunner.ToCSharp("a", RegexOptions.None, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void ToCSharp_names_NonBacktracking()
    {
        Assert.Equal("RegexOptions.IgnoreCase | RegexOptions.NonBacktracking",
            RegexRunner.OptionsToCSharp(RegexOptions.NonBacktracking | RegexOptions.IgnoreCase));
    }

    [Fact]
    public void ToCSharp_output_behaves_like_the_original()
    {
        // The verbatim string, unescaped as the compiler would, gives back the pattern.
        var code = RegexRunner.ToCSharp(RegexSamples.Pattern, RegexOptions.None, _250ms);
        var literal = code[("new Regex(@\"".Length)..code.IndexOf("\", RegexOptions", StringComparison.Ordinal)].Replace("\"\"", "\"", StringComparison.Ordinal);

        Assert.Equal(RegexSamples.Pattern, literal);
    }

    [Fact]
    public void Csv_has_a_header_with_group_names_and_quotes_commas_and_quotes()
    {
        var ok = Ok("(?<word>[^;]+);(.)?", "a,\"b\";x;c;");

        var csv = RegexRunner.MatchesToCsv(ok);

        Assert.Equal(
            """"
            #,Match,Index,Length,$1,word
            1,"a,""b"";x",0,7,x,"a,""b"""
            2,c;,8,2,,c

            """".ReplaceLineEndings("\r\n"), csv);
    }
}
