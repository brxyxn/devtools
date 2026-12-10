using System.Globalization;

namespace DevTools.UI.Tools.Uuid;

/// <summary>The decoded time in the viewer's zone and relative to now ("10:41:17.204 local (UTC+01:00) · 3 minutes ago").</summary>
// DEV NOTE: Core only deals in UTC (ARCHITECTURE: UTC DateTime everywhere); turning it into local time is display
// work, so it lives in the UI and reads the zone and "now" from the injected TimeProvider — like Go code that takes a
// *time.Location and a now func instead of calling time.Local and time.Now itself.
public static class UuidTimeText
{
    /// <summary>The line under the UTC timestamp.</summary>
    public static string LocalLine(DateTime utc, TimeProvider clock)
    {
        var zone = clock.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
        var offset = zone.GetUtcOffset(utc);
        var time = local.ToString(local.Date == utc.Date ? "HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        return $"{time} local ({Offset(offset)}) · {Ago(utc, clock.GetUtcNow().UtcDateTime)}";
    }

    // A zone's abbreviation ("CET") is not something .NET can give reliably on every OS (Windows names zones
    // "W. Europe Standard Time"), so the offset is shown instead: always correct, and what the user can compare.
    private static string Offset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "UTC";
        }

        var sign = offset < TimeSpan.Zero ? "−" : "+";
        return $"UTC{sign}{offset.Duration():hh\\:mm}";
    }

    /// <summary>"3 minutes ago", "in 2 hours", "just now".</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var delta = nowUtc - utc;
        var future = delta < TimeSpan.Zero;
        var span = delta.Duration();
        string amount;
        if (span < TimeSpan.FromSeconds(5))
        {
            return "just now";
        }
        else if (span < TimeSpan.FromMinutes(1))
        {
            amount = Unit((int)span.TotalSeconds, "second");
        }
        else if (span < TimeSpan.FromHours(1))
        {
            amount = Unit((int)span.TotalMinutes, "minute");
        }
        else if (span < TimeSpan.FromDays(1))
        {
            amount = Unit((int)span.TotalHours, "hour");
        }
        else if (span < TimeSpan.FromDays(31))
        {
            amount = Unit((int)span.TotalDays, "day");
        }
        else if (span < TimeSpan.FromDays(365))
        {
            amount = Unit((int)(span.TotalDays / 30.44), "month");
        }
        else
        {
            amount = Unit((int)(span.TotalDays / 365.25), "year");
        }

        return future ? $"in {amount}" : $"{amount} ago";
    }

    private static string Unit(int n, string unit) => $"{n.ToString("N0", CultureInfo.InvariantCulture)} {unit}{(n == 1 ? "" : "s")}";
}
