using System.Globalization;

namespace DevTools.Core.Uuid;

/// <summary>The page's wording, kept here so the Core tests check the exact sentences the spec gives.</summary>
public static class UuidText
{
    public const string EmptyDecode = "Paste a UUID above to see its version, variant and (for v1/v6/v7) the embedded time.";
    public const string InvalidTitle = "Not a valid UUID";
    public const string InvalidStatus = "✕ Decode input is not a UUID";
    public const string CountError = "Count must be 1–10,000";

    /// <summary>"v7".</summary>
    public static string Name(UuidVersion version) => $"v{(int)version}";

    /// <summary>The list head: "25 × v7".</summary>
    public static string ListHead(int count, UuidVersion version) => $"{Thousands(count)} × {Name(version)}";

    /// <summary>The status bar: "25 generated · v7 · sorted by time".</summary>
    public static string Generated(int count, UuidVersion version) =>
        $"{Thousands(count)} generated · {Name(version)}" + (version == UuidVersion.V7 ? " · sorted by time" : "");

    /// <summary>"25 UUIDs" / "1 UUID".</summary>
    public static string Uuids(int count) => $"{Thousands(count)} {(count == 1 ? "UUID" : "UUIDs")}";

    /// <summary>The Copy all toast: "Copied 25 UUIDs (one per line)".</summary>
    public static string CopiedAll(int count, CopySeparator separator) => $"Copied {Uuids(count)} ({separator switch
    {
        CopySeparator.Comma => "comma-separated",
        CopySeparator.CommaQuoted => "comma-separated, quoted",
        CopySeparator.JsonArray => "as JSON array",
        _ => "one per line",
    }})";

    /// <summary>The second badge: "Version 7 · Unix time + random".</summary>
    public static string VersionBadge(int version) => version switch
    {
        1 => "Version 1 · Gregorian time + node",
        4 => "Version 4 · random",
        6 => "Version 6 · reordered Gregorian time",
        7 => "Version 7 · Unix time + random",
        _ => $"Version {version}",
    };

    /// <summary>The Version row: "7 (bits 48–51 = 0111)".</summary>
    public static string VersionBits(int version) =>
        $"{version} (bits 48–51 = {Convert.ToString(version, 2).PadLeft(4, '0')})";

    /// <summary>The Variant row: "RFC 9562 (10xx · 0x9)".</summary>
    public static string Variant(UuidVariant variant, char digit) => variant switch
    {
        UuidVariant.Rfc9562 => $"RFC 9562 (10xx · 0x{digit})",
        UuidVariant.Ncs => "NCS (0xxx)",
        UuidVariant.Microsoft => "Microsoft (110x)",
        _ => "Reserved (111x)",
    };

    /// <summary>The Unix ms row: "1796204477204 · 0x01a236213b14".</summary>
    public static string UnixMs(long ms) => $"{ms.ToString(CultureInfo.InvariantCulture)} · 0x{ms.ToString("x12", CultureInfo.InvariantCulture)}";

    /// <summary>The UTC timestamp: "2026-12-02 09:41:17.204 UTC".</summary>
    public static string Utc(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>
    /// The error detail: every problem in one sentence, e.g. "Character 15 “g” is not a hex digit, and the value has
    /// 31 hex digits — a UUID needs 32 (8-4-4-4-12)."
    /// </summary>
    public static string ProblemSentence(IReadOnlyList<UuidProblem> problems)
    {
        var clauses = problems.Select(p => p.Message).ToList();
        var sentence = clauses.Count switch
        {
            0 => "",
            1 => clauses[0],
            2 => $"{clauses[0]}, and {clauses[1]}",
            _ => string.Join(", ", clauses[..^1]) + ", and " + clauses[^1],
        };

        return sentence.Length == 0 ? "" : char.ToUpperInvariant(sentence[0]) + sentence[1..] + ".";
    }

    /// <summary>The validate-many summary: "1,204 valid · 3 invalid".</summary>
    public static string BulkSummary(BulkValidation result) => $"{Thousands(result.Valid)} valid · {Thousands(result.Invalid)} invalid";

    /// <summary>1,204 — always with a comma, whatever the machine's culture.</summary>
    public static string Thousands(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
