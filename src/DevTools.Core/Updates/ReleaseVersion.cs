using System.Diagnostics.CodeAnalysis;

namespace DevTools.Core.Updates;

/// <summary>
/// A release version ("0.1.1", "v1.0.0-beta.2") compared by Semantic Versioning precedence: numbers first, and a
/// pre-release sorts before its release (1.0.0-beta &lt; 1.0.0). Build metadata after '+' is ignored.
/// </summary>
// DEV NOTE: System.Version cannot parse "1.0.0-beta", and Go's golang.org/x/mod/semver has no BCL counterpart, so
// this is the small part of SemVer we need. IComparable<T> is what Order()/Max() and the <, > helpers below use
// (Go: a Less method for sort.Slice; TS: a compare function).
public sealed record ReleaseVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<ReleaseVersion>
{
    public static bool TryParse(string? text, [NotNullWhen(true)] out ReleaseVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // Tags are "v0.1.0"; Velopack and assemblies use "0.1.0".
        var core = text.Trim().TrimStart('v', 'V').Split('+')[0];
        string? preRelease = null;
        if (core.IndexOf('-') is var dash and >= 0)
        {
            preRelease = core[(dash + 1)..];
            core = core[..dash];
            if (preRelease.Length == 0)
            {
                return false;
            }
        }

        var parts = core.Split('.');
        if (parts.Length != 3
            || !int.TryParse(parts[0], out var major) || major < 0
            || !int.TryParse(parts[1], out var minor) || minor < 0
            || !int.TryParse(parts[2], out var patch) || patch < 0)
        {
            return false;
        }

        version = new ReleaseVersion(major, minor, patch, preRelease);
        return true;
    }

    /// <summary>True when <paramref name="candidate"/> is a newer release than <paramref name="current"/>; false when either does not parse.</summary>
    public static bool IsNewer(string? candidate, string? current) =>
        TryParse(candidate, out var c) && TryParse(current, out var r) && c.CompareTo(r) > 0;

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byNumbers = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (byNumbers != 0)
        {
            return byNumbers;
        }

        // A release outranks any of its pre-releases.
        return (PreRelease, other.PreRelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => ComparePreRelease(PreRelease, other.PreRelease),
        };
    }

    // "beta.2" vs "beta.10": identifiers compared left to right, numbers numerically, numbers before words.
    private static int ComparePreRelease(string a, string b)
    {
        var left = a.Split('.');
        var right = b.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var leftIsNumber = int.TryParse(left[i], out var l);
            var rightIsNumber = int.TryParse(right[i], out var r);
            var result = (leftIsNumber, rightIsNumber) switch
            {
                (true, true) => l.CompareTo(r),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(left[i], right[i]),
            };
            if (result != 0)
            {
                return result;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() => PreRelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}
