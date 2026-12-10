using System.Text.RegularExpressions;

namespace DevTools.Core.JsonValidator;

/// <summary>
/// Recognises the usual "this was never JSON" inputs — an HTML error page from a proxy, an XML body, form data —
/// so the callout can say what happened instead of only "Unexpected '&lt;'".
/// </summary>
// DEV NOTE: [GeneratedRegex] makes the compiler write the matching code at build time (a source generator), so
// there is no regex parsing at runtime. Go's regexp.MustCompile at package level is the nearest habit.
public static partial class ContentSniffer
{
    /// <summary>Only called for text that failed to parse; returns null when nothing matches.</summary>
    public static SniffResult? Sniff(string text)
    {
        var t = text.TrimStart((char)0xFEFF, ' ', '\t', '\r', '\n');
        if (t.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            return new SniffResult("xml", "This is XML, not JSON", "Looks like an XML document was copied instead of a JSON response.");
        }

        if (t.StartsWith('<'))
        {
            return new SniffResult("html", "This is HTML, not JSON", HtmlHint(t));
        }

        var firstLine = t.Split('\n', 2)[0].TrimEnd('\r');
        if (firstLine.Length == t.TrimEnd().Length && FormData().IsMatch(firstLine))
        {
            return new SniffResult("form", "This looks like form data, not JSON",
                "key=value pairs joined by & are URL-encoded form data. A JSON object looks like {\"key\": \"value\"}.");
        }

        return null;
    }

    private static string HtmlHint(string html)
    {
        var title = Title().Match(html) is { Success: true } m ? Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim() : null;
        var tail = html.Length > 2000 ? html[^2000..] : html;
        var server = Server().Matches(tail) is { Count: > 0 } s ? s[^1].Groups[1].Value : null;
        server = server?.ToLowerInvariant() switch
        {
            "nginx" => "nginx",
            "apache" => "Apache",
            "cloudflare" => "Cloudflare",
            _ => server,
        };

        return (title, server) switch
        {
            ({ Length: > 0 }, not null) => $"Looks like a proxy error page ({title} from {server}) was copied instead of the API response.",
            ({ Length: > 0 }, null) => $"Looks like an HTML page (\"{title}\") was copied instead of the API response.",
            _ => "Looks like an HTML page was copied instead of the API response.",
        };
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Title();

    [GeneratedRegex(@"\b(nginx|apache|cloudflare)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Server();

    [GeneratedRegex(@"^[\w.\-\[\]%+]+=[^&\s]*(&[\w.\-\[\]%+]+=[^&\s]*)*$")]
    private static partial Regex FormData();
}
