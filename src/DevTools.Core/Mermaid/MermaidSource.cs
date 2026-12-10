using System.Text.RegularExpressions;

namespace DevTools.Core.Mermaid;

/// <summary>
/// Plain-text facts about Mermaid source that need no renderer: which diagram it is, templates and snippets, and the
/// <c>```mermaid</c> blocks of a Markdown file. Rendering itself is mermaid.js in the browser.
/// </summary>
public static partial class MermaidSource
{
    /// <summary>The diagram kind its header line declares. Skips blank lines, <c>%%</c> comments,
    /// <c>%%{init: …}%%</c> directives (also over several lines) and a <c>---</c> front-matter block.</summary>
    public static DiagramKind DetectKind(string source) => Header(source).Keyword switch
    {
        null => DiagramKind.Unknown,
        var k when k.Equals("flowchart", StringComparison.OrdinalIgnoreCase) || k.Equals("graph", StringComparison.OrdinalIgnoreCase)
            || k.Equals("flowchart-elk", StringComparison.OrdinalIgnoreCase) => DiagramKind.Flowchart,
        var k when k.Equals("sequenceDiagram", StringComparison.OrdinalIgnoreCase) => DiagramKind.Sequence,
        var k when k.StartsWith("classDiagram", StringComparison.OrdinalIgnoreCase) => DiagramKind.Class,
        var k when k.Equals("erDiagram", StringComparison.OrdinalIgnoreCase) => DiagramKind.EntityRelationship,
        var k when k.StartsWith("stateDiagram", StringComparison.OrdinalIgnoreCase) => DiagramKind.State,
        var k when k.Equals("gantt", StringComparison.OrdinalIgnoreCase) => DiagramKind.Gantt,
        _ => DiagramKind.Other,
    };

    /// <summary>The drawer's and footer's word for the kind: "flowchart", "sequence", "ER" …; other diagrams by their keyword ("pie").</summary>
    public static string KindLabel(string source)
    {
        var kind = DetectKind(source);
        return kind == DiagramKind.Other ? Header(source).Keyword! : KindLabel(kind);
    }

    public static string KindLabel(DiagramKind kind) => kind switch
    {
        DiagramKind.Flowchart => "flowchart",
        DiagramKind.Sequence => "sequence",
        DiagramKind.Class => "class",
        DiagramKind.EntityRelationship => "ER",
        DiagramKind.State => "state",
        DiagramKind.Gantt => "gantt",
        DiagramKind.Other => "diagram",
        _ => "empty",
    };

    /// <summary>The header keyword (<c>flowchart</c>, <c>pie</c> …) and its 1-based line, or nulls when there is none.</summary>
    public static (string? Keyword, int Line) Header(string source)
    {
        var lines = source.Split('\n');
        var i = 0;

        // Front matter (YAML between "---" lines) is only allowed at the very top.
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            i = 1;
            while (i < lines.Length && lines[i].Trim() != "---")
            {
                i++;
            }

            i++;
        }

        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("%%{", StringComparison.Ordinal))
            {
                // A directive may run over several lines until "}%%".
                while (i < lines.Length && !lines[i].Contains("}%%", StringComparison.Ordinal))
                {
                    i++;
                }

                continue;
            }

            if (line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            var end = line.AsSpan().IndexOfAny(" \t;:{");
            return (end < 0 ? line : line[..end], i + 1);
        }

        return (null, 0);
    }

    // ---- templates and snippets -------------------------------------------------------------------------------

    /// <summary>The six "New from template" diagrams, in menu order.</summary>
    public static IReadOnlyList<MermaidTemplate> Templates { get; } =
    [
        Template("flowchart", "Flowchart", "flowchart TD", """
            flowchart TD
              A[Cart] --> B{Signed in?}
              B -- No --> C[Guest checkout]
              B -- Yes --> D[Load saved address]
              C --> E[Payment]
              D --> E
              E --> F{Payment OK?}
              F -- Yes --> G[(Orders DB)]
              F -- No --> H[Show retry]
              H --> E
            %% re-renders 250 ms after you stop typing

            """),
        Template("sequence", "Sequence", "sequenceDiagram", """
            sequenceDiagram
              autonumber
              actor U as User
              participant W as Web app
              participant A as Auth API
              U->>W: Sign in
              W->>A: POST /token
              A-->>W: 200 access + refresh token
              W-->>U: Dashboard
              Note over W,A: Refresh 60 s before expiry

            """),
        Template("class", "Class", "classDiagram", """
            classDiagram
              class Order {
                +Guid Id
                +decimal Total
                +AddLine(Product p, int qty)
              }
              class OrderLine {
                +int Quantity
                +decimal Price
              }
              class Product {
                +string Sku
                +string Name
              }
              Order "1" *-- "many" OrderLine
              OrderLine --> Product

            """),
        Template("er", "Entity relationship", "erDiagram", """
            erDiagram
              CUSTOMER ||--o{ ORDER : places
              ORDER ||--|{ ORDER_LINE : contains
              PRODUCT ||--o{ ORDER_LINE : "ordered in"
              CUSTOMER {
                uuid id PK
                string email
              }
              ORDER {
                uuid id PK
                uuid customer_id FK
                datetime placed_at
              }

            """),
        Template("state", "State", "stateDiagram-v2", """
            stateDiagram-v2
              [*] --> Pending
              Pending --> Authorized : card accepted
              Pending --> Failed : card declined
              Authorized --> Captured : shipped
              Authorized --> Voided : cancelled
              Captured --> Refunded : returned
              Failed --> [*]
              Voided --> [*]
              Refunded --> [*]

            """),
        Template("gantt", "Gantt", "gantt", """
            gantt
              title Q1 release
              dateFormat YYYY-MM-DD
              section Build
                API changes      :a1, 2027-01-04, 10d
                UI               :a2, after a1, 8d
              section Ship
                Beta             :b1, after a2, 5d
                Release          :milestone, after b1, 0d

            """),
    ];

    // Raw string literals take the line endings of this file as checked out (CRLF on some Windows clones): normalise.
    private static MermaidTemplate Template(string id, string title, string firstLine, string source) =>
        new(id, title, firstLine, source.ReplaceLineEndings("\n"));

    /// <summary>The three "Insert snippet at cursor" entries.</summary>
    public static IReadOnlyList<MermaidSnippet> Snippets { get; } =
    [
        Snippet("decision", "Decision node", "  D{Decision?} -- Yes --> E[Next step]\n  D -- No --> F[Other step]\n", "Decision?"),
        Snippet("subgraph", "Subgraph", "  subgraph Group\n    S1[Step one] --> S2[Step two]\n  end\n", "Group"),
        Snippet("classdef", "classDef style", "  classDef highlight fill:#fef3c7,stroke:#d97706,stroke-width:2px\n  class A highlight\n", "highlight"),
    ];

    // The caret lands on the first word to change (the placeholder name), as in Monaco snippets.
    private static MermaidSnippet Snippet(string id, string title, string text, string caretAt) =>
        new(id, title, text, text.IndexOf(caretAt, StringComparison.Ordinal));

    /// <summary>
    /// Inserts a snippet at <paramref name="offset"/> (0-based, clamped). Snippets are whole lines: inserted in the
    /// middle of a line they start on a new line. Returns the new source and the caret offset in it.
    /// </summary>
    public static (string Source, int Caret) InsertSnippet(string source, int offset, MermaidSnippet snippet)
    {
        offset = Math.Clamp(offset, 0, source.Length);
        var prefix = offset > 0 && source[offset - 1] != '\n' ? "\n" : "";
        var text = prefix + snippet.Text;
        return (source.Insert(offset, text), offset + prefix.Length + snippet.CaretOffset);
    }

    // ---- positions --------------------------------------------------------------------------------------------

    /// <summary>The 0-based offset of a 1-based line and column (clamped to the text).</summary>
    public static int OffsetOf(string text, int line, int column)
    {
        var offset = 0;
        for (var l = 1; l < line; l++)
        {
            var next = text.IndexOf('\n', offset);
            if (next < 0)
            {
                return text.Length;
            }

            offset = next + 1;
        }

        var lineEnd = text.IndexOf('\n', offset);
        var length = (lineEnd < 0 ? text.Length : lineEnd) - offset;
        return offset + Math.Clamp(column - 1, 0, length);
    }

    /// <summary>The 1-based line and column of a 0-based offset.</summary>
    public static (int Line, int Column) PositionOf(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var line = 1;
        var lineStart = 0;
        for (var i = text.IndexOf('\n'); i >= 0 && i < offset; i = text.IndexOf('\n', i + 1))
        {
            line++;
            lineStart = i + 1;
        }

        return (line, offset - lineStart + 1);
    }

    /// <summary>The text of a 1-based line, without its line ending; empty when out of range.</summary>
    public static string LineText(string text, int line)
    {
        var lines = text.Split('\n');
        return line >= 1 && line <= lines.Length ? lines[line - 1].TrimEnd('\r') : "";
    }

    /// <summary>Lines as an editor counts them ("a\nb" and "a\nb\n" are 2 and 3); a trailing newline does not count here.</summary>
    public static int LineCount(string text) =>
        text.Length == 0 ? 0 : text.Count(c => c == '\n') + (text.EndsWith('\n') ? 0 : 1);

    // ---- Markdown ---------------------------------------------------------------------------------------------

    /// <summary>Every fenced <c>mermaid</c> block (<c>```mermaid</c>, <c>``` mermaid</c>, <c>~~~mermaid</c>) with the line of its fence.</summary>
    public static MarkdownExtract ExtractFromMarkdown(string markdown)
    {
        var lines = markdown.Split('\n');
        var blocks = new List<(int Line, string Source)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var open = OpeningFence().Match(lines[i].TrimEnd('\r'));
            if (!open.Success)
            {
                // Skip other fenced blocks whole, so a ```mermaid inside a ```markdown example is not taken.
                var other = AnyFence().Match(lines[i].TrimEnd('\r'));
                if (other.Success)
                {
                    i = CloseOf(lines, i + 1, other.Groups["fence"].Value);
                }

                continue;
            }

            var fence = open.Groups["fence"].Value;
            var close = CloseOf(lines, i + 1, fence);
            var body = lines[(i + 1)..Math.Min(close, lines.Length)].Select(l => l.TrimEnd('\r'));
            blocks.Add((i + 1, string.Join("\n", body) + "\n"));
            i = close;
        }

        return new MarkdownExtract(blocks);
    }

    // The index of the line closing a fence (same character, at least as long), or lines.Length when unclosed.
    private static int CloseOf(string[] lines, int from, string fence)
    {
        for (var j = from; j < lines.Length; j++)
        {
            var t = lines[j].Trim();
            if (t.Length >= fence.Length && t.All(c => c == fence[0]))
            {
                return j;
            }
        }

        return lines.Length;
    }

    // DEV NOTE: [GeneratedRegex] makes the compiler write the matching code at build time (no runtime Regex parsing),
    // like Go's regexp.MustCompile at package level, but checked and compiled ahead of time.
    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}|~{3,})\s*mermaid(?:\s.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningFence();

    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}|~{3,})")]
    private static partial Regex AnyFence();
}
