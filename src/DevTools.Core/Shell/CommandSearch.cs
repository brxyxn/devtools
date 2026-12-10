namespace DevTools.Core.Shell;

/// <summary>
/// Palette filtering: every word of the query must appear somewhere in the text, in any order, ignoring case.
/// "set ai" matches "Settings: AI providers". Same rule as the approved mockup.
/// </summary>
public static class CommandSearch
{
    /// <summary>True when every whitespace-separated word of <paramref name="query"/> occurs in <paramref name="text"/>.</summary>
    public static bool Matches(string text, string? query) =>
        Words(query).All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Splits <paramref name="text"/> into plain and highlighted runs: every place a query word occurs is a
    /// highlighted run. Overlapping hits are merged. Empty query → one plain run.
    /// </summary>
    public static IReadOnlyList<TextRun> Highlight(string text, string? query)
    {
        var marked = new bool[text.Length];
        foreach (var word in Words(query))
        {
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                Array.Fill(marked, true, at, word.Length);
            }
        }

        var runs = new List<TextRun>();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || marked[i] != marked[start])
            {
                runs.Add(new TextRun(text[start..i], marked[start]));
                start = i;
            }
        }

        return runs;
    }

    private static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>A piece of text, highlighted or not.</summary>
public readonly record struct TextRun(string Text, bool IsMatch);
