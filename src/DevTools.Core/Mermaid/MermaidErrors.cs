using System.Globalization;
using System.Text.RegularExpressions;

namespace DevTools.Core.Mermaid;

/// <summary>
/// A parse error as the editor shows it: the line (and column when known), a short sentence ("expected “}” to close
/// node F") and, for an unclosed node, the code it is about (<c>F{Payment OK?</c>) with the sentence before it
/// (<see cref="Lead"/>: "expected “}” to close node"), which the callout shows as "… close node <c>F{Payment OK?</c>".
/// </summary>
public sealed record MermaidProblem(int Line, int? Column, string Message, string? Code = null, string? Lead = null)
{
    /// <summary>The squiggle's inline text: "Parse error: expected “}” to close node F".</summary>
    public string Inline => $"Parse error: {Message}";

    /// <summary>The editor footer: "Line 7, Col 22", or "Line 7" when the column is unknown.</summary>
    public string Position => Column is { } c
        ? $"Line {Line.ToString(CultureInfo.InvariantCulture)}, Col {c.ToString(CultureInfo.InvariantCulture)}"
        : $"Line {Line.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>Turns mermaid.js parse errors into the editor's wording.</summary>
/// <remarks>
/// mermaid has two kinds of parser. The older diagrams (flowchart, sequence, class, ER, state, gantt) use Jison: the
/// error carries <c>hash.loc</c> and a message such as "Parse error on line 7: … Expecting 'SQE', … got 'NEWLINE'".
/// The newer ones (pie, packet, gitGraph, architecture …) use Langium and report a line and column. The browser half
/// (<c>mermaid-interop.js</c>) sends whatever position it found; this class fills the gaps from the message and
/// the source and writes the sentence.
/// </remarks>
public static partial class MermaidErrors
{
    private static readonly Dictionary<char, char> _closers = new() { ['['] = ']', ['('] = ')', ['{'] = '}' };

    /// <param name="message">The error's message as mermaid wrote it.</param>
    /// <param name="source">The source that failed.</param>
    /// <param name="line">1-based line from the error object, if it had one.</param>
    /// <param name="column">1-based column from the error object, if it had one.</param>
    public static MermaidProblem Describe(string message, string source, int? line, int? column)
    {
        var lineCount = Math.Max(1, MermaidSource.LineCount(source));
        var at = line ?? LineFromMessage(message) ?? 1;
        at = Math.Clamp(at, 1, lineCount);

        // An unclosed node shape: the parser only notices at the end of the line or later, so look back a few lines
        // for the line whose bracket was never closed, and point at its end, where the closer belongs. Flowcharts only:
        // in other diagrams brackets are often free text ("A->>B: retry (once").
        var flowchart = MermaidSource.DetectKind(source) == DiagramKind.Flowchart;
        for (var l = at; flowchart && l >= Math.Max(1, at - 3); l--)
        {
            var text = MermaidSource.LineText(source, l);
            if (Unclosed(text) is { } open)
            {
                var id = NodeIdBefore(text, open.Index);
                var lead = $"expected “{open.Closer}” to close {(id.Length > 0 ? "node" : "the shape")}";
                var code = text[(open.Index - id.Length)..].Trim();
                return new MermaidProblem(l, text.TrimEnd().Length + 1, id.Length > 0 ? $"{lead} {id}" : lead, code, lead);
            }
        }

        return new MermaidProblem(at, column, Sentence(message));
    }

    /// <summary>"on line 7" / "line 7" / "at line 7" in a message, as a fallback when the error has no position.</summary>
    public static int? LineFromMessage(string message)
    {
        var match = LineNumber().Match(message);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    /// <summary>The source is over mermaid's <c>maxTextSize</c>: nothing is rendered.</summary>
    public static string TooLong => $"Diagram source is over {MermaidLimits.MaxSourceChars.ToString("N0", CultureInfo.InvariantCulture)} characters";

    // The last opening bracket of a node shape on the line that has no closer, outside quoted text and comments.
    private static (int Index, char Closer)? Unclosed(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("%%", StringComparison.Ordinal))
        {
            return null;
        }

        var stack = new Stack<(int Index, char Closer)>();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (quoted)
            {
                continue;
            }
            else if (_closers.TryGetValue(c, out var closer))
            {
                stack.Push((i, closer));
            }
            else if (stack.Count > 0 && c == stack.Peek().Closer)
            {
                stack.Pop();
            }
            else if (stack.Count == 0 && c is ']' or ')' or '}')
            {
                // A stray closer: not the "unclosed node" case.
                return null;
            }
        }

        // The outermost unclosed opener names the node: F{Payment OK? → "{" at F.
        return stack.Count > 0 ? stack.Last() : null;
    }

    private static string NodeIdBefore(string line, int index)
    {
        var start = index;
        while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] is '_' or '-' or '.'))
        {
            start--;
        }

        return line[start..index];
    }

    // The useful part of a mermaid message: "unexpected end of line" from Jison's "Expecting …, got 'NEWLINE'",
    // otherwise its first line that is not the "Parse error on line N:" header, the echoed source or the ^ marker.
    private static string Sentence(string message)
    {
        var got = GotToken().Match(message);
        if (got.Success)
        {
            return $"unexpected {Token(got.Groups[1].Value)}";
        }

        if (message.Contains("Lexical error", StringComparison.OrdinalIgnoreCase))
        {
            return "unrecognised text";
        }

        var lines = message.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("Parse error on line", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("...", StringComparison.Ordinal)
                && !l.All(c => c is '-' or '^'))
            .Select(l => ParsingFailed().Replace(l, ""))
            .Where(l => l.Length > 0)
            .ToList();
        var first = lines.Count > 0 ? lines[0] : "the diagram could not be read";
        first = first.TrimEnd('.');
        return first.Length > 0 && char.IsUpper(first[0]) && (first.Length == 1 || !char.IsUpper(first[1])) ? char.ToLowerInvariant(first[0]) + first[1..] : first;
    }

    private static string Token(string token) => token switch
    {
        "NEWLINE" or "NL" => "end of line",
        "EOF" => "end of the diagram",
        "SPACE" => "space",
        "SEMI" => "“;”",
        "PIPE" => "“|”",
        "AMP" => "“&”",
        "COLON" => "“:”",
        "SQS" => "“[”",
        "SQE" => "“]”",
        "PS" => "“(”",
        "PE" => "“)”",
        "DIAMOND_START" => "“{”",
        "DIAMOND_STOP" => "“}”",
        "LINK" or "ARROW_POINT" or "START_LINK" => "arrow",
        _ when token.Length == 1 => $"“{token}”",
        _ => $"“{token.ToLowerInvariant()}”",
    };

    [GeneratedRegex(@"\bline\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex LineNumber();

    [GeneratedRegex(@"got '([^']+)'")]
    private static partial Regex GotToken();

    [GeneratedRegex(@"^(?:Error:\s*)?(?:Parsing failed:\s*)?", RegexOptions.IgnoreCase)]
    private static partial Regex ParsingFailed();
}
