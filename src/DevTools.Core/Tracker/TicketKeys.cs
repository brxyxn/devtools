using System.Text.RegularExpressions;

namespace DevTools.Core.Tracker;

/// <summary>
/// Ticket keys such as <c>PAY-1423</c>: an upper-case letter, more upper-case letters or digits, a dash, a number.
/// <c>ops-88</c> is not a key (lower case); <c>A1-2</c> is.
/// </summary>
// DEV NOTE: `partial` + [GeneratedRegex] makes the compiler generate the regex matcher as C# code at build time
// (no runtime parsing, AOT-friendly). Go's regexp.MustCompile at package level is the nearest equivalent.
public static partial class TicketKeys
{
    [GeneratedRegex(@"(?<![A-Za-z0-9-])[A-Z][A-Z0-9]+-\d+(?![A-Za-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    /// <summary>Every ticket key in <paramref name="text"/>, in order, without duplicates.</summary>
    public static IReadOnlyList<string> Find(string? text) =>
        string.IsNullOrEmpty(text) ? [] : KeyPattern().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>True when the whole string is one ticket key.</summary>
    public static bool IsKey(string? value) =>
        value is not null && KeyPattern().Match(value) is { Success: true } m && m.Length == value.Length;

    /// <summary>The prefix before the dash: <c>PAY-1423</c> → <c>PAY</c>.</summary>
    public static string Prefix(string key) => key[..key.IndexOf('-', StringComparison.Ordinal)];

    /// <summary>
    /// The URL for <paramref name="key"/> from the per-prefix templates in Settings
    /// (<c>{"PAY": "https://jira.example.com/browse/{key}"}</c>), or null when no template matches. A template for
    /// <c>*</c> applies to every prefix without its own.
    /// </summary>
    public static string? UrlFor(string key, IReadOnlyDictionary<string, string>? templates)
    {
        if (templates is null || !IsKey(key))
        {
            return null;
        }

        if (!templates.TryGetValue(Prefix(key), out var template) && !templates.TryGetValue("*", out template))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(template) ? null : template.Replace("{key}", Uri.EscapeDataString(key), StringComparison.Ordinal);
    }
}
