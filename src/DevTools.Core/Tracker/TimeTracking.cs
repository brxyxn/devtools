using System.Globalization;
using System.Text.RegularExpressions;

namespace DevTools.Core.Tracker;

// v1.15.0 time tracking. The clock is not a ticking counter: a running clock is a stored start time with no end,
// so time keeps counting while the app is closed. Everything here is pure (no I/O): TrackerService decides when
// entries start and stop, and the store saves them in the same SaveChanges as the item.

/// <summary>What a <see cref="TimeEntry"/> records.</summary>
public enum TimeEntryKind
{
    /// <summary>A session: from <see cref="TimeEntry.StartUtc"/> to <see cref="TimeEntry.EndUtc"/> (null while running).</summary>
    Clock,

    /// <summary>A hand edit: <see cref="TimeEntry.Minutes"/> (may be negative) added to <see cref="TimeEntry.Day"/>.</summary>
    Correction,
}

/// <summary>One clock session or one correction of an item's time.</summary>
public sealed class TimeEntry
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public TimeEntryKind Kind { get; set; }

    /// <summary>When the clock started; for a correction, when it was made.</summary>
    public DateTime StartUtc { get; set; }

    /// <summary>When the clock stopped; null while it runs. A correction has its creation time here too.</summary>
    public DateTime? EndUtc { get; set; }

    /// <summary>The local day a correction applies to. Null for clock entries (their days come from the times).</summary>
    public DateOnly? Day { get; set; }

    /// <summary>Minutes a correction adds to its day (negative takes time away). 0 for clock entries.</summary>
    public int Minutes { get; set; }

    public bool IsRunning => Kind == TimeEntryKind.Clock && EndUtc is null;

    public TimeEntry Clone() => (TimeEntry)MemberwiseClone();
}

/// <summary>Filters for <see cref="ITrackerStore.TimeEntriesAsync"/>. Entries of soft-deleted items are never returned.</summary>
/// <param name="ItemIds">Only entries of these items.</param>
/// <param name="FromUtc">With <paramref name="ToUtc"/>: clock entries that overlap [FromUtc, ToUtc).</param>
/// <param name="ToUtc">End of the clock range (exclusive).</param>
/// <param name="FromDay">With <paramref name="ToDay"/>: corrections on these days (inclusive).</param>
/// <param name="ToDay">Last day of the correction range.</param>
/// <param name="RunningOnly">Only clocks that are still running.</param>
public sealed record TimeEntryQuery(
    IReadOnlyCollection<Guid>? ItemIds = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    DateOnly? FromDay = null,
    DateOnly? ToDay = null,
    bool RunningOnly = false)
{
    public static TimeEntryQuery Running { get; } = new(RunningOnly: true);

    /// <summary>Does <paramref name="entry"/> match? Both stores use this, so their rules can't drift.</summary>
    public bool Matches(TimeEntry entry)
    {
        if (ItemIds is not null && !ItemIds.Contains(entry.ItemId))
        {
            return false;
        }

        if (RunningOnly)
        {
            return entry.IsRunning;
        }

        if (entry.Kind == TimeEntryKind.Clock && FromUtc is { } from && ToUtc is { } to)
        {
            return entry.StartUtc < to && (entry.EndUtc is null || entry.EndUtc > from);
        }

        if (entry.Kind == TimeEntryKind.Correction && FromDay is { } first && ToDay is { } last)
        {
            return entry.Day >= first && entry.Day <= last;
        }

        // A range was given for the other kind only: this entry is outside it.
        return FromUtc is null && FromDay is null;
    }
}

/// <summary>Entries to insert or update and entries to delete, saved together with items in one transaction.</summary>
public sealed record TimeEntryChanges(IReadOnlyList<TimeEntry> Save, IReadOnlyList<Guid> Delete)
{
    public static TimeEntryChanges None { get; } = new([], []);

    public bool IsEmpty => Save.Count == 0 && Delete.Count == 0;
}

/// <summary>One item's time as Today and the Edit time popover show it.</summary>
/// <param name="Day">Time counted on the day asked for.</param>
/// <param name="Total">Time across all days.</param>
/// <param name="Days">How many days have time ("across 3 days").</param>
/// <param name="Running">The clock runs now.</param>
/// <param name="Sessions">The day's clock sessions, clipped to the day, oldest first.</param>
public sealed record ItemTime(TimeSpan Day, TimeSpan Total, int Days, bool Running, IReadOnlyList<TimeSession> Sessions)
{
    public static ItemTime None { get; } = new(TimeSpan.Zero, TimeSpan.Zero, 0, false, []);

    /// <summary>Anything to show: recorded time or a running clock.</summary>
    public bool HasTime => Running || Total > TimeSpan.Zero || Day > TimeSpan.Zero;
}

/// <summary>A clock session in local time; <see cref="End"/> is null while it runs.</summary>
public sealed record TimeSession(DateTime Start, DateTime? End, TimeSpan Duration);

/// <summary>How an item stands against its estimate.</summary>
public enum EstimateState
{
    /// <summary>No estimate.</summary>
    None,

    /// <summary>Still within it.</summary>
    Within,

    /// <summary>Over it (done or not): amber.</summary>
    Over,

    /// <summary>Done within it: green with ✓.</summary>
    Beaten,
}

/// <summary>The Done toast's estimate line: the whole message and the part to colour.</summary>
public sealed record DoneResult(string Message, string Highlight, bool Beaten);

/// <summary>Sums, splits at local midnight, and estimate states. Pure functions over entries.</summary>
public static class TimeMath
{
    /// <summary>The longest time one day can hold, and so the most a day can be set to.</summary>
    public const int MaxDayMinutes = 24 * 60;

    /// <summary>The largest estimate accepted (999 h).</summary>
    public const int MaxEstimateMinutes = 999 * 60;

    /// <summary>Should this item's clock run? Tasks and tickets that are Doing and not deleted.</summary>
    public static bool ShouldRun(Item? item) =>
        item is { Status: ItemStatus.Doing, DeletedUtc: null } && item.Kind != ItemKind.Note;

    /// <summary>UTC start and end (exclusive) of a local day.</summary>
    public static (DateTime Start, DateTime End) DayBoundsUtc(DateOnly day, TimeZoneInfo zone) =>
        (StartOfDayUtc(day, zone), StartOfDayUtc(day.AddDays(1), zone));

    /// <summary>Monday of the week <paramref name="day"/> is in.</summary>
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>Time per local day: clocks split at midnight, corrections added to their day. Days never go below zero.</summary>
    public static Dictionary<DateOnly, TimeSpan> ByDay(IEnumerable<TimeEntry> entries, DateTime nowUtc, TimeZoneInfo zone)
    {
        var days = new Dictionary<DateOnly, TimeSpan>();
        foreach (var entry in entries)
        {
            if (entry.Kind == TimeEntryKind.Correction)
            {
                if (entry.Day is { } d)
                {
                    days[d] = days.GetValueOrDefault(d) + TimeSpan.FromMinutes(entry.Minutes);
                }

                continue;
            }

            var start = entry.StartUtc;
            var end = entry.EndUtc ?? nowUtc;
            if (end <= start)
            {
                continue;
            }

            // DEV NOTE: walk the local days the session touches and add the part that falls on each (Go: loop with
            // t.AddDate(0, 0, 1)). A session from 23:00 to 01:00 adds 1 h to each day; nothing is stored twice.
            var day = DayOf(start, zone);
            while (true)
            {
                var (dayStart, dayEnd) = DayBoundsUtc(day, zone);
                var part = Min(end, dayEnd) - Max(start, dayStart);
                if (part > TimeSpan.Zero)
                {
                    days[day] = days.GetValueOrDefault(day) + part;
                }

                if (end <= dayEnd)
                {
                    break;
                }

                day = day.AddDays(1);
            }
        }

        foreach (var key in days.Keys.ToList())
        {
            if (days[key] < TimeSpan.Zero)
            {
                days[key] = TimeSpan.Zero;
            }
        }

        return days;
    }

    /// <summary>Time counted on one local day.</summary>
    public static TimeSpan On(IEnumerable<TimeEntry> entries, DateOnly day, DateTime nowUtc, TimeZoneInfo zone) =>
        ByDay(entries, nowUtc, zone).GetValueOrDefault(day);

    /// <summary>One item's time for <paramref name="day"/>: the day, the total, the day count and the day's sessions.</summary>
    public static ItemTime Summarize(IEnumerable<TimeEntry> itemEntries, DateOnly day, DateTime nowUtc, TimeZoneInfo zone)
    {
        var entries = itemEntries.ToList();
        if (entries.Count == 0)
        {
            return ItemTime.None;
        }

        var byDay = ByDay(entries, nowUtc, zone);
        var (dayStart, dayEnd) = DayBoundsUtc(day, zone);
        var sessions = entries
            .Where(e => e.Kind == TimeEntryKind.Clock && e.StartUtc < dayEnd && (e.EndUtc ?? nowUtc) > dayStart)
            .OrderBy(e => e.StartUtc)
            .Select(e =>
            {
                var start = Max(e.StartUtc, dayStart);
                var end = e.EndUtc is { } stopped ? Min(stopped, dayEnd) : (DateTime?)null;
                var duration = (end ?? Min(nowUtc, dayEnd)) - start;
                return new TimeSession(ToLocal(start, zone), end is { } x ? ToLocal(x, zone) : null, duration < TimeSpan.Zero ? TimeSpan.Zero : duration);
            })
            .ToList();
        return new ItemTime(
            byDay.GetValueOrDefault(day),
            byDay.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t),
            byDay.Count(kv => kv.Value > TimeSpan.Zero),
            entries.Any(e => e.IsRunning),
            sessions);
    }

    /// <summary>Where the item stands against its estimate. Compared in whole minutes, as shown.</summary>
    public static EstimateState Estimate(int? estimateMinutes, TimeSpan total, bool done)
    {
        if (estimateMinutes is not { } estimate)
        {
            return EstimateState.None;
        }

        if (WholeMinutes(total) > estimate)
        {
            return EstimateState.Over;
        }

        return done ? EstimateState.Beaten : EstimateState.Within;
    }

    /// <summary>"3h 10m of 4h · 50m left" / "… · 55m over".</summary>
    public static string Progress(TimeSpan total, int estimateMinutes)
    {
        var spent = WholeMinutes(total);
        var rest = estimateMinutes - spent;
        var tail = rest >= 0 ? $"{TimeFormat.Minutes(rest)} left" : $"{TimeFormat.Minutes(-rest)} over";
        return $"{TimeFormat.Short(total)} of {TimeFormat.Minutes(estimateMinutes)} · {tail}";
    }

    /// <summary>The Done toast's line for an item with an estimate; null without one.</summary>
    public static DoneResult? Done(TimeSpan total, int? estimateMinutes)
    {
        if (estimateMinutes is not { } estimate)
        {
            return null;
        }

        var spent = WholeMinutes(total);
        var took = TimeFormat.Short(total);
        var limit = TimeFormat.Minutes(estimate);
        if (spent > estimate)
        {
            var over = $"{TimeFormat.Minutes(spent - estimate)} over";
            return new DoneResult($"Done in {took} — {over} your {limit} estimate", over, false);
        }

        if (spent == estimate)
        {
            return new DoneResult($"Done in {took} — right on your {limit} estimate", "right on", true);
        }

        var under = $"{TimeFormat.Minutes(estimate - spent)} under";
        return new DoneResult($"Done in {took} — {under} your {limit} estimate", under, true);
    }

    /// <summary>Whole minutes, rounded down: what the formats show.</summary>
    public static int WholeMinutes(TimeSpan time) => time <= TimeSpan.Zero ? 0 : (int)Math.Floor(time.TotalMinutes);

    public static DateOnly DayOf(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(ToLocal(utc, zone));

    private static DateTime ToLocal(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    private static DateTime StartOfDayUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A zone that skips midnight on a DST change: the day starts at the first valid local time.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}

/// <summary>Durations as the Tracker writes and reads them: "&lt;1m", "45m", "1h 24m", "11h".</summary>
// DEV NOTE: [GeneratedRegex] makes the compiler write the matcher at build time (no runtime parsing of the
// pattern), like Go's regexp.MustCompile at package level but checked when building. The class must be `partial`.
public static partial class TimeFormat
{
    public const string ParseHint = "Use 1h 30m, 90m or 1:30";

    /// <summary>A duration for chips and cells. Under a minute "&lt;1m"; 10 h and more as hours only.</summary>
    public static string Short(TimeSpan time) =>
        time > TimeSpan.Zero && time < TimeSpan.FromMinutes(1) ? "<1m" : Minutes(TimeMath.WholeMinutes(time));

    /// <summary>
    /// Report totals and the summary line: hours and minutes at any size ("13h 10m", "18h 40m"), where a chip would
    /// say "13h".
    /// </summary>
    public static string Long(TimeSpan time)
    {
        var minutes = TimeMath.WholeMinutes(time);
        return minutes < 600 ? Short(time) : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";
    }

    /// <summary>Whole minutes: "0m", "45m", "1h", "1h 24m", "11h".</summary>
    public static string Minutes(int minutes)
    {
        if (minutes < 60)
        {
            return $"{Math.Max(0, minutes)}m";
        }

        var hours = minutes / 60;
        var rest = minutes % 60;
        return hours >= 10 || rest == 0 ? $"{hours}h" : $"{hours}h {rest}m";
    }

    /// <summary>
    /// Reads "1h 24m", "1h24m", "1h", "90m", "90 min", "1.5h", "1:30" or a bare number of minutes. Returns false for
    /// anything else, including negative values.
    /// </summary>
    public static bool TryParse(string? text, out int minutes)
    {
        minutes = 0;
        var clean = text?.Trim().ToLowerInvariant() ?? "";
        if (clean.Length == 0)
        {
            return false;
        }

        if (ClockPattern().Match(clean) is { Success: true } clock)
        {
            minutes = (int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture) * 60) + int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture);
            return true;
        }

        if (int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out var bare))
        {
            minutes = bare;
            return true;
        }

        var match = UnitsPattern().Match(clean);
        if (!match.Success || (!match.Groups["h"].Success && !match.Groups["m"].Success))
        {
            return false;
        }

        var total = 0.0;
        if (match.Groups["h"].Success)
        {
            total += double.Parse(match.Groups["h"].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * 60;
        }

        if (match.Groups["m"].Success)
        {
            total += int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
        }

        if (total > int.MaxValue / 2)
        {
            return false;
        }

        minutes = (int)Math.Round(total, MidpointRounding.AwayFromZero);
        return true;
    }

    [GeneratedRegex(@"^(\d{1,3}):([0-5]\d)$", RegexOptions.CultureInvariant)]
    private static partial Regex ClockPattern();

    [GeneratedRegex(@"^(?:(?<h>\d{1,3}(?:[.,]\d+)?)\s*h(?:ours?|rs?)?)?\s*(?:(?<m>\d{1,5})\s*m(?:in(?:utes?|s)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitsPattern();
}

/// <summary>One row of the Time report: an item's time per day of the week.</summary>
/// <param name="Item">The task or ticket.</param>
/// <param name="Days">Seven values, Monday first.</param>
/// <param name="Total">The week's total for the item.</param>
/// <param name="AllTime">The item's total across all days (what its estimate is compared with).</param>
/// <param name="Estimate">How <paramref name="AllTime"/> stands against the item's estimate.</param>
public sealed record TimeReportRow(Item Item, IReadOnlyList<TimeSpan> Days, TimeSpan Total, TimeSpan AllTime, EstimateState Estimate);

/// <summary>The Time tab's week: rows sorted by total, per-day totals and the summary counts.</summary>
public sealed record TimeReport(
    DateOnly WeekStart,
    IReadOnlyList<TimeReportRow> Rows,
    IReadOnlyList<TimeSpan> DayTotals,
    TimeSpan Total,
    int EstimatesBeaten,
    int EstimatesFinished)
{
    public static TimeReport Empty(DateOnly weekStart) => new(weekStart, [], [.. Enumerable.Repeat(TimeSpan.Zero, 7)], TimeSpan.Zero, 0, 0);

    /// <summary>
    /// Builds the week from <paramref name="items"/> and all of their entries (every day, so estimates compare with the
    /// whole-task total). Items with no time that week are left out. "beat N of M" counts items done that week that
    /// have an estimate.
    /// </summary>
    public static TimeReport Build(DateOnly weekStart, IEnumerable<Item> items, IEnumerable<TimeEntry> entries, DateTime nowUtc, TimeZoneInfo zone)
    {
        var byItem = entries.GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => g.ToList());
        var rows = new List<TimeReportRow>();
        var beaten = 0;
        var finished = 0;
        var weekEnd = weekStart.AddDays(6);
        foreach (var item in items.Where(i => i.DeletedUtc is null && i.Kind != ItemKind.Note))
        {
            if (!byItem.TryGetValue(item.Id, out var list))
            {
                continue;
            }

            var byDay = TimeMath.ByDay(list, nowUtc, zone);
            var days = Enumerable.Range(0, 7).Select(d => byDay.GetValueOrDefault(weekStart.AddDays(d))).ToList();
            var total = days.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
            var running = list.Any(e => e.IsRunning);
            if (total <= TimeSpan.Zero && !(running && TimeMath.DayOf(nowUtc, zone) is var today && today >= weekStart && today <= weekEnd))
            {
                continue;
            }

            var allTime = byDay.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
            var done = item.Status == ItemStatus.Done;
            var state = TimeMath.Estimate(item.EstimateMinutes, allTime, done);
            rows.Add(new TimeReportRow(item, days, total, allTime, state));

            if (done && item.EstimateMinutes is not null && item.DoneUtc is { } doneUtc &&
                TimeMath.DayOf(doneUtc, zone) is var doneDay && doneDay >= weekStart && doneDay <= weekEnd)
            {
                finished++;
                if (state == EstimateState.Beaten)
                {
                    beaten++;
                }
            }
        }

        rows = [.. rows.OrderByDescending(r => r.Total).ThenBy(r => r.Item.Title, StringComparer.CurrentCultureIgnoreCase)];
        var dayTotals = Enumerable.Range(0, 7).Select(d => rows.Aggregate(TimeSpan.Zero, (sum, r) => sum + r.Days[d])).ToList();
        return new TimeReport(weekStart, rows, dayTotals, dayTotals.Aggregate(TimeSpan.Zero, (sum, t) => sum + t), beaten, finished);
    }

    /// <summary>"30 Nov – 6 Dec", or "7–13 Dec" within one month.</summary>
    public static string RangeLabel(DateOnly weekStart)
    {
        var end = weekStart.AddDays(6);
        return weekStart.Month == end.Month
            ? $"{weekStart.Day}–{end.Day} {end.ToString("MMM", CultureInfo.InvariantCulture)}"
            : $"{weekStart.ToString("d MMM", CultureInfo.InvariantCulture)} – {end.ToString("d MMM", CultureInfo.InvariantCulture)}";
    }
}
