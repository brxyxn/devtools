using System.Globalization;
using System.Text;
using DevTools.Core.Json;

namespace DevTools.Core.JsonViewer;

/// <summary>Every sentence and number format the JSON Viewer shows, so tests can check them without rendering.</summary>
public static class ViewerText
{
    /// <summary>Largest input accepted (file, paste or clipboard).</summary>
    public const long MaxInputBytes = 50L * 1024 * 1024;

    /// <summary>Inputs above this are not saved for the next session.</summary>
    public const long MaxSavedBytes = 10L * 1024 * 1024;

    /// <summary>Most expanded paths kept in <c>treeState</c>.</summary>
    public const int MaxSavedExpanded = 2000;

    /// <summary>Values are cut here in a row (the row's width usually cuts them first).</summary>
    public const int MaxRowValueChars = 200;

    /// <summary>"1 key", "9 keys", "6,402 nodes".</summary>
    public static string Plural(long n, string one, string many) => n == 1 ? $"1 {one}" : $"{Thousands(n)} {many}";

    /// <summary>"4,811": the same separators on every machine.</summary>
    public static string Thousands(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>"742 B", "183.6 KB", "12.0 MB" (1024-based, one decimal).</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>"184 KB", "512 B", "52 MB": sizes in toasts, rounded to whole units.</summary>
    public static string RoundSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{Math.Round(bytes / 1024.0).ToString(CultureInfo.InvariantCulture)} KB",
        _ => $"{Math.Round(bytes / 1048576.0).ToString(CultureInfo.InvariantCulture)} MB",
    };

    /// <summary>"11 ms", "0.4 ms", "&lt;0.1 ms".</summary>
    public static string Duration(TimeSpan t) => t.TotalMilliseconds switch
    {
        < 0.1 => "<0.1 ms",
        < 1 => t.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms",
        _ => Math.Round(t.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms",
    };

    /// <summary>"File too large (52.3 MB). The limit is 50 MB."</summary>
    public static string TooLarge(long bytes) =>
        $"File too large ({(bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture)} MB). The limit is {MaxInputBytes / 1048576} MB.";

    /// <summary>"184.2 KB · 4,811 lines · 6,402 nodes" (the tree box head).</summary>
    public static string TreeHead(JsonDocumentIndex index) =>
        $"{Size(index.SizeBytes)} · {Plural(index.Lines, "line", "lines")} · {Plural(index.Nodes.Count, "node", "nodes")}";

    /// <summary>"Depth 6 · 6,402 nodes · 249 matches" (the status bar's right side).</summary>
    public static string StatusSummary(JsonDocumentIndex index, int? matches) =>
        $"Depth {index.MaxDepth} · {Plural(index.Nodes.Count, "node", "nodes")}" + (matches is { } m ? $" · {Plural(m, "match", "matches")}" : "");

    /// <summary>"1 match", "3 matches": the badge on a collapsed container.</summary>
    public static string MatchBadge(int n) => Plural(n, "match", "matches");

    /// <summary>"1 of 249", or "No matches".</summary>
    public static string MatchCount(int current, int total) =>
        total == 0 ? "No matches" : $"{Thousands(current + 1)} of {Thousands(total)}";

    /// <summary>"Indexed search · 184 KB in 3 ms".</summary>
    public static string SearchNote(long sizeBytes, TimeSpan elapsed) =>
        $"Indexed search · {RoundSize(sizeBytes)} in {Duration(elapsed)}";

    // ---------- the error state ----------

    /// <summary>"Can’t build the tree: unexpected end of input — line 4,812, column 1".</summary>
    public static string ErrorTitle(JsonSyntaxError error)
    {
        var message = FirstSentence(error.Message);
        message = message.Length > 0 ? char.ToLowerInvariant(message[0]) + message[1..] : message;
        return $"Can’t build the tree: {message} — line {Thousands(error.At.Line)}, column {Thousands(error.At.Column)}";
    }

    /// <summary>
    /// "2 brackets are still open: [ from line 2, column 13 and { from line 4,790, column 5. The file looks truncated
    /// (download cut off at 180 KB?)." for a truncated text; otherwise the parser's hint, or null.
    /// </summary>
    public static string? ErrorDetail(JsonTreeBuildResult result, long inputBytes)
    {
        if (result.LooksTruncated)
        {
            var parts = result.Unclosed.Select(b => $"{b.Bracket} from line {Thousands(b.At.Line)}, column {Thousands(b.At.Column)}").ToList();
            var list = parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";
            var count = result.Unclosed.Count == 1 ? "1 bracket is still open" : $"{result.Unclosed.Count} brackets are still open";
            return $"{count}: {list}. The file looks truncated (download cut off at {RoundSize(inputBytes)}?).";
        }

        return result.Error?.Hint;
    }

    /// <summary>"Unexpected end of input — line 4812, column 1. Expected ',' or ']'" (the line under the error in the editor).</summary>
    public static string InlineError(JsonSyntaxError error)
    {
        var first = FirstSentence(error.Message);
        var rest = error.Message.Length > first.Length ? error.Message[(first.Length + 1)..].TrimStart() : "";
        var at = $"{first} — line {error.At.Line}, column {error.At.Column}";
        return rest.Length == 0 ? at : $"{at}. {rest}";
    }

    // Up to the first ". " (the parser writes "Unexpected end of input. Expected …").
    private static string FirstSentence(string message)
    {
        var dot = message.IndexOf(". ", StringComparison.Ordinal);
        return dot < 0 ? message : message[..dot];
    }

    // ---------- toasts ----------

    /// <summary>"Pasted 184 KB — tree built in 11 ms".</summary>
    public static string Pasted(long bytes, TimeSpan elapsed) => $"Pasted {RoundSize(bytes)} — tree built in {Duration(elapsed)}";

    /// <summary>"Copied value: " plus the first 60 chars of the value, on one line.</summary>
    public static string CopiedValue(string value)
    {
        var oneLine = value.ReplaceLineEndings(" ");
        return "Copied value: " + (oneLine.Length > 60 ? oneLine[..60] + "…" : oneLine);
    }

    /// <summary>"Cleared orders-response.json (184 KB)".</summary>
    public static string Cleared(string fileName, string text) => $"Cleared {fileName} ({RoundSize(Encoding.UTF8.GetByteCount(text))})";

    /// <summary>"Match 2 of 249 · $.orders[1].customer.email".</summary>
    public static string MatchToast(int current, int total, string path) => $"Match {Thousands(current + 1)} of {Thousands(total)} · {path}";
}
