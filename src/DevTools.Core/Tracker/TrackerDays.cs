namespace DevTools.Core.Tracker;

/// <summary>
/// Day arithmetic in the user's local time zone. "Today" is the local calendar day, so unfinished items roll over
/// at local midnight: nothing is rewritten at midnight; an open item whose day is before today simply counts as
/// pending from then on, and keeps its <see cref="Item.OriginDay"/> for the age.
/// </summary>
public static class TrackerDays
{
    // DEV NOTE: TimeProvider.LocalTimeZone is the machine's zone in the app and whatever a test sets on its fake
    // clock, so tests can run "as if in Tokyo" without touching the machine settings.
    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>The local day a UTC instant falls on.</summary>
    public static DateOnly DayOf(DateTime utc, TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), clock.LocalTimeZone));

    /// <summary>Local wall-clock time of a UTC instant.</summary>
    public static DateTime ToLocal(DateTime utc, TimeProvider clock) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), clock.LocalTimeZone);

    /// <summary>UTC instant of a local day and time ("today at 14:00").</summary>
    public static DateTime ToUtc(DateOnly day, TimeOnly time, TimeProvider clock) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time, DateTimeKind.Unspecified), clock.LocalTimeZone);

    /// <summary>Whole days between the origin day and today; 0 when it is today or later.</summary>
    public static int Age(DateOnly originDay, DateOnly today) => Math.Max(0, today.DayNumber - originDay.DayNumber);

    /// <summary>The working day before <paramref name="day"/>: Friday for a Monday (or a weekend day), otherwise yesterday.</summary>
    public static DateOnly PreviousWorkday(DateOnly day)
    {
        var previous = day.AddDays(-1);
        while (previous.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            previous = previous.AddDays(-1);
        }

        return previous;
    }
}
