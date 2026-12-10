using System.Globalization;

namespace DevTools.Core.Mermaid;

/// <summary>Diagram names: checking a new one, the next free "untitled", and export file names.</summary>
public static class DiagramNames
{
    public const int MaxLength = 120;
    public const string Extension = ".mmd";
    public const string Untitled = "untitled";

    // Characters no file system accepts in a name (Windows is the strictest), so an export never fails on its name.
    private static readonly char[] _invalid = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    /// <summary>
    /// Checks a name typed for a diagram. Surrounding spaces and a trailing <c>.mmd</c> are dropped; names are unique
    /// without regard to case (<c>Checkout-Flow</c> clashes with <c>checkout-flow</c>).
    /// </summary>
    /// <param name="name">The name as typed.</param>
    /// <param name="existing">The other diagrams' names (leave out the diagram being renamed).</param>
    public static NameResult Validate(string name, IEnumerable<string> existing)
    {
        var clean = WithoutExtension(name.Trim()).Trim();
        if (clean.Length == 0)
        {
            return new NameResult.Empty();
        }

        if (clean.Length > MaxLength)
        {
            return new NameResult.TooLong(MaxLength);
        }

        var bad = clean.FirstOrDefault(c => char.IsControl(c) || Array.IndexOf(_invalid, c) >= 0);
        if (bad != default)
        {
            return new NameResult.InvalidChars(bad);
        }

        var taken = existing.FirstOrDefault(e => string.Equals(e, clean, StringComparison.OrdinalIgnoreCase));
        return taken is null ? new NameResult.Ok(clean) : new NameResult.Taken(taken);
    }

    /// <summary>The sentence under the name field for a refused name, or null for <see cref="NameResult.Ok"/>.</summary>
    public static string? Problem(NameResult result) => result switch
    {
        NameResult.Empty => "Give the diagram a name",
        NameResult.TooLong t => $"Names are limited to {t.MaxLength} characters",
        NameResult.InvalidChars c => $"A name can’t contain “{(char.IsControl(c.Char) ? "control characters" : c.Char.ToString())}”",
        NameResult.Taken t => $"A diagram named {t.Existing} already exists",
        _ => null,
    };

    /// <summary><c>untitled</c>, then <c>untitled-2</c>, <c>untitled-3</c> … (the first one not taken, any case).</summary>
    public static string NextUntitled(IEnumerable<string> existing)
    {
        var names = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(Untitled))
        {
            return Untitled;
        }

        for (var n = 2; ; n++)
        {
            var name = $"{Untitled}-{n.ToString(CultureInfo.InvariantCulture)}";
            if (!names.Contains(name))
            {
                return name;
            }
        }
    }

    /// <summary><c>checkout-flow@2x.png</c> for PNG above 1x, otherwise <c>checkout-flow.svg</c> / <c>.png</c> / <c>.pdf</c>.</summary>
    public static string ExportFileName(string name, ExportFormat format, int scale) => format switch
    {
        ExportFormat.Png when scale > 1 => $"{name}@{scale.ToString(CultureInfo.InvariantCulture)}x.png",
        _ => name + ExportExtension(format),
    };

    /// <summary>The default name in the export dialog's field (without extension): <c>checkout-flow@2x</c> for PNG 2x.</summary>
    public static string ExportStem(string name, ExportFormat format, int scale) =>
        Path.GetFileNameWithoutExtension(ExportFileName(name, format, scale));

    public static string ExportExtension(ExportFormat format) => format switch
    {
        ExportFormat.Svg => ".svg",
        ExportFormat.Pdf => ".pdf",
        _ => ".png",
    };

    /// <summary>A diagram name from an opened file: <c>flows/checkout.mmd</c> → <c>checkout</c>, cut to <see cref="MaxLength"/> and cleaned of characters names refuse.</summary>
    public static string FromFileName(string fileName)
    {
        // By hand rather than Path.GetFileNameWithoutExtension, which on Windows reads "a:b.md" as the drive "a:".
        var last = fileName.Replace('\\', '/').Split('/')[^1];
        var dot = last.LastIndexOf('.');
        var stem = (dot > 0 ? last[..dot] : last).Trim();
        var clean = new string(stem.Select(c => char.IsControl(c) || Array.IndexOf(_invalid, c) >= 0 ? '-' : c).ToArray());
        clean = clean.Length > MaxLength ? clean[..MaxLength] : clean;
        return clean.Length == 0 ? Untitled : clean;
    }

    /// <summary><c>checkout-flow</c> → <c>checkout-flow.mmd</c>.</summary>
    public static string Display(string name) => name + Extension;

    private static string WithoutExtension(string name) =>
        name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : name;
}

/// <summary>The drawer's "when" text: "edited 1 h ago", "yesterday", "28 Nov".</summary>
public static class RelativeTime
{
    private static readonly CultureInfo _inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// Minutes and hours on the same local day, "yesterday" for the previous local calendar day, else the date (with
    /// the year when it is not this year). Calendar days are counted in <paramref name="zone"/>, the user's time zone.
    /// </summary>
    // DEV NOTE: TimeZoneInfo is passed in rather than read from TimeZoneInfo.Local so tests are the same on every
    // machine (Go: passing a *time.Location instead of using time.Local).
    public static string Format(DateTime updatedUtc, DateTime nowUtc, TimeZoneInfo zone)
    {
        var elapsed = nowUtc - updatedUtc;
        var then = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(updatedUtc, DateTimeKind.Utc), zone);
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone);

        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "edited just now";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"edited {((int)elapsed.TotalMinutes).ToString(_inv)} min ago";
        }

        if (then.Date == now.Date)
        {
            return $"edited {((int)elapsed.TotalHours).ToString(_inv)} h ago";
        }

        if (then.Date == now.Date.AddDays(-1))
        {
            return "yesterday";
        }

        return then.Year == now.Year ? then.ToString("d MMM", _inv) : then.ToString("d MMM yyyy", _inv);
    }
}
