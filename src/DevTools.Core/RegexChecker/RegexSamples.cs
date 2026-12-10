namespace DevTools.Core.RegexChecker;

/// <summary>The approved design's examples (the Regex Checker frames in the Penpot design).</summary>
public static class RegexSamples
{
    /// <summary>Ticket keys with two named groups: <c>key</c> = $1, <c>num</c> = $2.</summary>
    public const string Pattern = @"\b(?<key>[A-Z]{2,5})-(?<num>\d+)\b";

    /// <summary>Turns each key into a Markdown link.</summary>
    public const string Replacement = "[$1-${num}](https://jira.acme.dev/browse/${key}-$2)";

    /// <summary>Provenance shown in the test text's head.</summary>
    public const string SourceName = "git log --oneline";

    /// <summary>Five commits, LF line ends, 244 chars; 5 matches at 8, 53, 134, 185 and 203.</summary>
    public static readonly string Text = string.Join('\n',
        "a3f9c21 PAY-1423 Fix flaky checkout E2E test",
        "7be0d4e OPS-88 Rotate staging DB credentials",
        "c41e9aa chore: bump Npgsql to 9.0.2",
        "19fd2b0 PAY-1431 Retry idempotent webhook deliveries (refs PAY-1423)",
        "e02c7f3 WEB-907 Lazy-load the order history table");

    /// <summary>The timeout state's pattern: a nested quantifier anchored at both ends.</summary>
    public const string CatastrophicPattern = "^(a+)+$";

    /// <summary>52 a's and a '!': <see cref="CatastrophicPattern"/> tries every split of the a's before failing.</summary>
    public static readonly string CatastrophicText = new string('a', 52) + "!";
}
