using System.Globalization;
using DevTools.Core.Json;

namespace DevTools.Core.JsonNormalizer;

/// <summary>The Normalizer's wording, kept here so it is tested without a browser.</summary>
public static class NormalizerText
{
    /// <summary>"812 B", "6.1 KB", "52.3 MB" (1 KB = 1024 B, one decimal) — the same format as the other JSON tools.</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>The status bar's options: "snake_case · recursive · acronyms as words", "camelCase · top level only · acronyms preserved · sorted".</summary>
    public static string OptionsLabel(NormalizeOptions options) =>
        $"{KeyCaseConverter.Label(options.Case)} · {(options.Recursive ? "recursive" : "top level only")} · " +
        $"{(options.Acronyms == AcronymStyle.Preserve ? "acronyms preserved" : "acronyms as words")}" +
        (options.SortKeys ? " · sorted" : "");

    /// <summary>"38 keys renamed", "1 key renamed".</summary>
    public static string Renamed(int count) => count == 1 ? "1 key renamed" : $"{N(count)} keys renamed";

    /// <summary>"17 already snake_case".</summary>
    public static string Already(int count, KeyCase target) => $"{N(count)} already {KeyCaseConverter.Label(target)}";

    /// <summary>"1 collision", "3 collisions".</summary>
    public static string Collisions(int count) => count == 1 ? "1 collision" : $"{N(count)} collisions";

    /// <summary>The rename table's After cell: "user_id_2 (collision)" for a suffixed key.</summary>
    public static string After(KeyRename rename) => rename.IsCollision ? $"{rename.After} (collision)" : rename.After;

    /// <summary>"1 key collision at $.Users[0].profile", "3 key collisions — first at $.a", prefixed "Stopped: " under the Fail rule.</summary>
    public static string CollisionTitle(IReadOnlyList<KeyCollision> collisions, bool stopped)
    {
        var first = collisions[0].ObjectPath;
        var title = collisions.Count == 1
            ? $"1 key collision at {first}"
            : $"{N(collisions.Count)} key collisions — first at {first}";
        return stopped ? "Stopped: " + title : title;
    }

    /// <summary>
    /// The callout's explanation of one collision under a rule: <c>"user_id" and "userId" both map to "user_id". Kept
    /// the first, renamed the second to "user_id_2". No values were lost.</c>
    /// </summary>
    public static string CollisionText(KeyCollision collision, CollisionRule rule)
    {
        var keys = collision.InputKeys;
        var two = keys.Count == 2;
        var head = $"{Join(keys.Select(Quote).ToList())} {(two ? "both" : "all")} map to {Quote(collision.Target)}.";
        var suffixed = Enumerable.Range(0, keys.Count).Where(i => collision.OutputKeys[i] != collision.Target).Select(i => Quote(collision.OutputKeys[i])).ToList();
        return rule switch
        {
            CollisionRule.KeepFirst => $"{head} Kept the first, renamed {(two ? "the second" : "the others")} to {Join(suffixed)}. No values were lost.",
            CollisionRule.KeepSecond => $"{head} Kept the second, renamed {(two ? "the first" : "the others")} to {Join(suffixed)}. No values were lost.",
            CollisionRule.LeaveUnrenamed => $"{head} Left {(two ? "both" : $"all {keys.Count}")} keys unrenamed. Output is mixed case.",
            _ => $"{head} No output while collisions exist — pick another collision rule.",
        };
    }

    /// <summary>The red callout's title: "Input is not valid JSON — line 13, column 7".</summary>
    public static string ErrorTitle(JsonSyntaxError error) => $"Input is not valid JSON — line {error.At.Line}, column {error.At.Column}";

    /// <summary>
    /// "Trailing comma: expected a property name after ',' on line 12. The output below is the last valid result and
    /// won’t update until the input parses." The kind is named from the shared parser's error code.
    /// </summary>
    public static string ErrorExplanation(JsonSyntaxError error, string text)
    {
        string what;
        if (error.Code == "trailing-comma")
        {
            var offset = TextLines.OffsetOf(text, error.At);
            var comma = text.LastIndexOf(',', Math.Clamp(offset - 1, 0, Math.Max(0, text.Length - 1)));
            var line = comma < 0 ? error.At.Line : TextLines.PositionAt(text, comma).Line;
            var expected = error.Message.StartsWith("Expected a property name", StringComparison.Ordinal) ? "a property name" : "a value";
            what = $"expected {expected} after ',' on line {line}";
        }
        else
        {
            what = char.ToLowerInvariant(error.Message[0]) + error.Message[1..].TrimEnd('.');
        }

        return $"{Kind(error.Code)}: {what}. The output below is the last valid result and won’t update until the input parses.";
    }

    /// <summary>A short name for a syntax error code, as the error callout opens with it.</summary>
    public static string Kind(string code) => code switch
    {
        "trailing-comma" => "Trailing comma",
        "expected-property-name" => "Missing property name",
        "expected-colon" => "Missing colon",
        "expected-comma-or-brace" or "expected-comma-or-bracket" => "Missing comma",
        "unterminated-string" => "Unterminated string",
        "control-character" => "Control character",
        "invalid-escape" => "Invalid escape",
        "invalid-number" => "Invalid number",
        "invalid-literal" => "Invalid value",
        "unexpected-character" => "Unexpected character",
        "unexpected-end" => "Unexpected end of input",
        "extra-content" => "Extra content",
        "comment" or "unterminated-comment" => "Comment",
        _ => "Syntax error",
    };

    private static string Quote(string s) => $"\"{s}\"";

    // "a", "a and b", "a, b and c".
    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
