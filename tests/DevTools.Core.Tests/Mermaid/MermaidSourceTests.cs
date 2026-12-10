using DevTools.Core.Mermaid;

namespace DevTools.Core.Tests.Mermaid;

/// <summary>The v1.9.0 spec's Core cases: kind detection, templates, snippets, Markdown blocks, names, relative time.</summary>
public class MermaidSourceTests
{
    // ---------- DetectKind ----------

    [Theory]
    [InlineData("flowchart TD\n  A --> B\n", DiagramKind.Flowchart)]
    [InlineData("graph LR\n  A --> B\n", DiagramKind.Flowchart)]
    [InlineData("sequenceDiagram\n  A->>B: hi\n", DiagramKind.Sequence)]
    [InlineData("classDiagram\n  class A\n", DiagramKind.Class)]
    [InlineData("erDiagram\n  A ||--o{ B : has\n", DiagramKind.EntityRelationship)]
    [InlineData("stateDiagram-v2\n  [*] --> A\n", DiagramKind.State)]
    [InlineData("gantt\n  title x\n", DiagramKind.Gantt)]
    [InlineData("pie title Pets\n  \"Dogs\" : 3\n", DiagramKind.Other)]
    [InlineData("", DiagramKind.Unknown)]
    [InlineData("\n  \n%% only a comment\n", DiagramKind.Unknown)]
    public void DetectKind_reads_the_header_line(string source, DiagramKind expected) =>
        Assert.Equal(expected, MermaidSource.DetectKind(source));

    [Fact]
    public void DetectKind_skips_comments_front_matter_and_init_directives()
    {
        Assert.Equal(DiagramKind.Sequence, MermaidSource.DetectKind("%% comment\n\nsequenceDiagram\n"));
        Assert.Equal(DiagramKind.Gantt, MermaidSource.DetectKind("---\ntitle: x\n---\ngantt\n"));
        Assert.Equal(DiagramKind.Class, MermaidSource.DetectKind("%%{init: {'theme': 'forest'}}%%\nclassDiagram\n"));
        Assert.Equal(DiagramKind.State, MermaidSource.DetectKind("%%{\n  init: { 'theme': 'dark' }\n}%%\nstateDiagram\n"));
        Assert.Equal(DiagramKind.Flowchart, MermaidSource.DetectKind("flowchart\r\n  A --> B\r\n"));
    }

    [Fact]
    public void KindLabel_names_other_diagrams_by_keyword()
    {
        Assert.Equal("flowchart", MermaidSource.KindLabel("graph TD\n"));
        Assert.Equal("ER", MermaidSource.KindLabel("erDiagram\n"));
        Assert.Equal("pie", MermaidSource.KindLabel("pie title Pets\n"));
        Assert.Equal("mindmap", MermaidSource.KindLabel("mindmap\n  root\n"));
        Assert.Equal("empty", MermaidSource.KindLabel(""));
    }

    // ---------- templates and snippets ----------

    [Fact]
    public void Six_templates_each_start_with_their_first_line_and_detect_as_their_kind()
    {
        Assert.Equal(["Flowchart", "Sequence", "Class", "Entity relationship", "State", "Gantt"], MermaidSource.Templates.Select(t => t.Title));
        Assert.All(MermaidSource.Templates, t =>
        {
            Assert.StartsWith(t.FirstLine + "\n", t.Source, StringComparison.Ordinal);
            Assert.DoesNotContain('\r', t.Source);
        });
        Assert.Equal(
            [DiagramKind.Flowchart, DiagramKind.Sequence, DiagramKind.Class, DiagramKind.EntityRelationship, DiagramKind.State, DiagramKind.Gantt],
            MermaidSource.Templates.Select(t => MermaidSource.DetectKind(t.Source)));
    }

    [Fact]
    public void Flowchart_template_is_the_mockups_ten_line_checkout_flow()
    {
        var flow = MermaidSource.Templates[0].Source;
        Assert.Equal(11, MermaidSource.LineCount(flow));
        Assert.Equal("  E --> F{Payment OK?}", MermaidSource.LineText(flow, 7));
    }

    [Fact]
    public void Three_snippets_with_the_caret_inside_their_text()
    {
        Assert.Equal(["Decision node", "Subgraph", "classDef style"], MermaidSource.Snippets.Select(s => s.Title));
        Assert.All(MermaidSource.Snippets, s => Assert.InRange(s.CaretOffset, 0, s.Text.Length - 1));
    }

    [Fact]
    public void InsertSnippet_at_start_middle_and_end()
    {
        var snippet = new MermaidSnippet("x", "X", "  X[New]\n", 2);
        const string source = "flowchart TD\n  A --> B\n";

        var (atStart, caretStart) = MermaidSource.InsertSnippet(source, 0, snippet);
        Assert.Equal("  X[New]\nflowchart TD\n  A --> B\n", atStart);
        Assert.Equal(2, caretStart);

        // At the start of line 2.
        var (atLine, caretLine) = MermaidSource.InsertSnippet(source, 13, snippet);
        Assert.Equal("flowchart TD\n  X[New]\n  A --> B\n", atLine);
        Assert.Equal(15, caretLine);

        // In the middle of a line: the snippet starts on a new line.
        var (inLine, caretIn) = MermaidSource.InsertSnippet(source, 5, snippet);
        Assert.Equal("flowc\n  X[New]\nhart TD\n  A --> B\n", inLine);
        Assert.Equal(8, caretIn);

        var (atEnd, caretEnd) = MermaidSource.InsertSnippet(source, source.Length, snippet);
        Assert.Equal(source + "  X[New]\n", atEnd);
        Assert.Equal(source.Length + 2, caretEnd);
        Assert.Equal('X', atEnd[caretEnd]);

        // No trailing newline: the snippet still gets its own line.
        var (noNewline, caretNo) = MermaidSource.InsertSnippet("graph TD", 8, snippet);
        Assert.Equal("graph TD\n  X[New]\n", noNewline);
        Assert.Equal(11, caretNo);
    }

    [Fact]
    public void Offsets_and_positions_round_trip()
    {
        const string text = "ab\ncde\n\nf";
        Assert.Equal(0, MermaidSource.OffsetOf(text, 1, 1));
        Assert.Equal(4, MermaidSource.OffsetOf(text, 2, 2));
        Assert.Equal(6, MermaidSource.OffsetOf(text, 2, 99));
        Assert.Equal(text.Length, MermaidSource.OffsetOf(text, 9, 1));
        Assert.Equal((2, 2), MermaidSource.PositionOf(text, 4));
        Assert.Equal((3, 1), MermaidSource.PositionOf(text, 7));
        Assert.Equal((4, 2), MermaidSource.PositionOf(text, text.Length));
    }

    // ---------- Markdown ----------

    [Fact]
    public void ExtractFromMarkdown_finds_no_one_or_two_blocks_with_their_lines()
    {
        Assert.Empty(MermaidSource.ExtractFromMarkdown("# Title\n\nNo diagrams.\n```js\nx\n```\n").Blocks);

        var one = MermaidSource.ExtractFromMarkdown("# Flow\n\n```mermaid\nflowchart TD\n  A --> B\n```\n").Blocks;
        Assert.Equal([(3, "flowchart TD\n  A --> B\n")], one);

        const string two = "# Docs\r\n\r\n``` mermaid\r\ngraph LR\r\n  A --> B\r\n```\r\ntext\r\n~~~mermaid\r\nsequenceDiagram\r\n  A->>B: hi\r\n~~~\r\n";
        var blocks = MermaidSource.ExtractFromMarkdown(two).Blocks;
        Assert.Equal(2, blocks.Count);
        Assert.Equal((3, "graph LR\n  A --> B\n"), blocks[0]);
        Assert.Equal((8, "sequenceDiagram\n  A->>B: hi\n"), blocks[1]);
    }

    [Fact]
    public void ExtractFromMarkdown_ignores_mermaid_inside_another_fence_and_takes_an_unclosed_block_to_the_end()
    {
        const string nested = "````markdown\n```mermaid\ngraph TD\n```\n````\n```mermaid\npie\n";
        Assert.Equal([(6, "pie\n\n")], MermaidSource.ExtractFromMarkdown(nested).Blocks);
    }

    // ---------- names ----------

    [Fact]
    public void NextUntitled_takes_the_first_free_number()
    {
        Assert.Equal("untitled", DiagramNames.NextUntitled([]));
        Assert.Equal("untitled-3", DiagramNames.NextUntitled(["untitled", "untitled-2"]));
        Assert.Equal("untitled-2", DiagramNames.NextUntitled(["Untitled", "untitled-3"]));
    }

    [Fact]
    public void Validate_names()
    {
        Assert.Equal(new NameResult.Taken("checkout-flow"), DiagramNames.Validate("Checkout-Flow", ["checkout-flow"]));
        Assert.Equal(new NameResult.InvalidChars('/'), DiagramNames.Validate("a/b", []));
        Assert.Equal(new NameResult.Ok("checkout-flow"), DiagramNames.Validate("  checkout-flow.mmd ", ["other"]));
        Assert.IsType<NameResult.Empty>(DiagramNames.Validate("  .mmd", []));
        Assert.IsType<NameResult.TooLong>(DiagramNames.Validate(new string('a', 121), []));
        Assert.Equal("A diagram named checkout-flow already exists", DiagramNames.Problem(new NameResult.Taken("checkout-flow")));
    }

    [Fact]
    public void Export_and_file_names()
    {
        Assert.Equal("checkout-flow@2x.png", DiagramNames.ExportFileName("checkout-flow", ExportFormat.Png, 2));
        Assert.Equal("checkout-flow.png", DiagramNames.ExportFileName("checkout-flow", ExportFormat.Png, 1));
        Assert.Equal("checkout-flow.svg", DiagramNames.ExportFileName("checkout-flow", ExportFormat.Svg, 2));
        Assert.Equal("checkout-flow.pdf", DiagramNames.ExportFileName("checkout-flow", ExportFormat.Pdf, 2));
        Assert.Equal("checkout-flow@2x", DiagramNames.ExportStem("checkout-flow", ExportFormat.Png, 2));
        Assert.Equal("checkout", DiagramNames.FromFileName("docs/checkout.mmd"));
        Assert.Equal("a-b", DiagramNames.FromFileName("a:b.md"));
    }

    // ---------- relative time ----------

    [Fact]
    public void RelativeTime_minutes_hours_yesterday_and_dates()
    {
        var zone = TimeZoneInfo.Utc;
        var now = new DateTime(2026, 12, 2, 15, 0, 0, DateTimeKind.Utc);

        Assert.Equal("edited 59 min ago", RelativeTime.Format(now.AddMinutes(-59), now, zone));
        Assert.Equal("edited 1 h ago", RelativeTime.Format(now.AddHours(-1), now, zone));
        Assert.Equal("yesterday", RelativeTime.Format(new DateTime(2026, 12, 1, 23, 0, 0, DateTimeKind.Utc), now, zone));
        Assert.Equal("28 Nov", RelativeTime.Format(now.AddDays(-4), now, zone));
        Assert.Equal("28 Nov 2025", RelativeTime.Format(new DateTime(2025, 11, 28, 9, 0, 0, DateTimeKind.Utc), now, zone));
        Assert.Equal("edited just now", RelativeTime.Format(now.AddSeconds(-20), now, zone));
    }

    [Fact]
    public void RelativeTime_counts_calendar_days_in_the_users_zone()
    {
        // 06:00 UTC on 2 Dec is 01:00 on 2 Dec in New York (UTC−5): 3 hours earlier was 22:00 on 1 Dec there.
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");
        var now = new DateTime(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc);
        Assert.Equal("yesterday", RelativeTime.Format(now.AddHours(-3), now, zone));
        Assert.Equal("edited 3 h ago", RelativeTime.Format(now.AddHours(-3), now, TimeZoneInfo.Utc));
        Assert.Equal("edited 30 min ago", RelativeTime.Format(now.AddMinutes(-30), now, zone));
    }

    // ---------- errors and wording ----------

    [Fact]
    public void Unclosed_node_is_reported_at_the_end_of_its_line()
    {
        var source = MermaidSource.Templates[0].Source.Replace("F{Payment OK?}", "F{Payment OK?", StringComparison.Ordinal);

        // mermaid notices on a later line; the problem still points at line 7, where "}" is missing.
        var problem = MermaidErrors.Describe("Parse error on line 8:\n...\n---^\nExpecting 'DIAMOND_STOP', got 'NEWLINE'", source, 8, 3);

        Assert.Equal(new MermaidProblem(7, 22, "expected “}” to close node F", "F{Payment OK?", "expected “}” to close node"), problem);
        Assert.Equal("Parse error: expected “}” to close node F", problem.Inline);
        Assert.Equal("Line 7, Col 22", problem.Position);
    }

    [Fact]
    public void Other_errors_keep_mermaids_position_and_a_short_sentence()
    {
        var jison = MermaidErrors.Describe("Parse error on line 2:\nsequenceDiagram  A-x\n------------------^\nExpecting 'TXT', got 'NEWLINE'",
            "sequenceDiagram\n  A-x\n", null, null);
        Assert.Equal(new MermaidProblem(2, null, "unexpected end of line"), jison);
        Assert.Equal("Line 2", jison.Position);

        var langium = MermaidErrors.Describe("Parsing failed: Expecting token of type 'EOF' but found `oops`.", "pie\n  oops\n", 2, 3);
        Assert.Equal(new MermaidProblem(2, 3, "expecting token of type 'EOF' but found `oops`"), langium);

        Assert.Equal(3, MermaidErrors.LineFromMessage("Lexical error on line 3. Unrecognized text."));
        Assert.Null(MermaidErrors.LineFromMessage("No diagram type detected"));
    }

    [Fact]
    public void Wording()
    {
        Assert.Equal("Rendered in 38 ms", MermaidText.Rendered(37.6));
        Assert.Equal("Copied 10 lines of Mermaid source", MermaidText.CopiedSource(string.Concat(Enumerable.Repeat("a\n", 10))));
        Assert.Equal("Copied SVG markup (6.1 KB)", MermaidText.CopiedSvg(6246));
        Assert.Equal("2x · 1040×1120", MermaidText.ScaleLabel(2, 520, 560));
        Assert.Equal("Saved checkout-flow@2x.png (1040 × 1120)", MermaidText.Exported("checkout-flow@2x.png", ExportFormat.Png, 1040, 1120));
        Assert.Equal("Reduced to 1.6x — canvas limit", MermaidText.Reduced(1.67));
        Assert.Equal("Block 2 (sequence, line 12)", MermaidText.Block(1, 12, "sequenceDiagram\n"));
        Assert.Equal("Saved 10:38", MermaidText.Saved(new DateTime(2026, 12, 2, 10, 38, 0, DateTimeKind.Utc), TimeZoneInfo.Utc));
        Assert.Equal("Diagram source is over 200,000 characters", MermaidErrors.TooLong);
    }
}
