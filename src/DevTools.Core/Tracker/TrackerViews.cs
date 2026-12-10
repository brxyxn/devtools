using System.Globalization;
using System.Text;

namespace DevTools.Core.Tracker;

/// <summary>How the Today view groups items.</summary>
public enum TodayGrouping
{
    ByStatus,
    ByPriority,
}

/// <summary>A titled group of rows in the Today view.</summary>
/// <param name="Key">Stable id for the group: "doing", "p1", …</param>
/// <param name="Title">Group heading: "Doing", "P1".</param>
/// <param name="Status">The status the group stands for, or null for a priority group.</param>
/// <param name="Items">Rows in order.</param>
public sealed record ItemGroup(string Key, string Title, ItemStatus? Status, IReadOnlyList<Item> Items);

/// <summary>Pure view logic for the tracker pages: grouping, history summaries, search, the stand-up text.</summary>
public static class TrackerViews
{
    /// <summary>Status groups in the mockup's order: Doing, To do, Blocked, Done. Empty groups are kept (except Done), so the quick-add row has a place.</summary>
    public static IReadOnlyList<ItemGroup> Group(IEnumerable<Item> items, TodayGrouping grouping)
    {
        var ordered = items.OrderBy(i => i.SortOrder).ThenBy(i => i.CreatedUtc).ToList();
        if (grouping == TodayGrouping.ByStatus)
        {
            ItemStatus[] order = [ItemStatus.Doing, ItemStatus.Todo, ItemStatus.Blocked, ItemStatus.Done];
            return order.Select(s => new ItemGroup(s.ToString().ToLowerInvariant(), StatusLabel(s), s, ordered.Where(i => i.Status == s).ToList())).ToList();
        }

        // By priority: open items by P1, P2, P3, none; done items last.
        var open = ordered.Where(i => i.Status != ItemStatus.Done).ToList();
        return
        [
            new ItemGroup("p1", "P1", null, open.Where(i => i.Priority == 1).ToList()),
            new ItemGroup("p2", "P2", null, open.Where(i => i.Priority == 2).ToList()),
            new ItemGroup("p3", "P3", null, open.Where(i => i.Priority == 3).ToList()),
            new ItemGroup("none", "No priority", null, open.Where(i => i.Priority is null).ToList()),
            new ItemGroup("done", "Done", ItemStatus.Done, ordered.Where(i => i.Status == ItemStatus.Done).ToList()),
        ];
    }

    public static string StatusLabel(ItemStatus status) => status switch
    {
        ItemStatus.Todo => "To do",
        ItemStatus.Doing => "Doing",
        ItemStatus.Blocked => "Blocked",
        _ => "Done",
    };

    /// <summary>Next status when the circle is clicked: To do → Doing → Done → To do. Blocked goes to Doing.</summary>
    public static ItemStatus Cycle(ItemStatus status) => status switch
    {
        ItemStatus.Todo => ItemStatus.Doing,
        ItemStatus.Doing => ItemStatus.Done,
        ItemStatus.Blocked => ItemStatus.Doing,
        _ => ItemStatus.Todo,
    };

    /// <summary>Matches the History search: title, ticket key, tags, details (case-insensitive).</summary>
    public static bool Matches(Item item, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        var q = search.Trim().TrimStart('#');
        return item.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (item.TicketKey?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
            || (item.Details?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
            || item.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// History days, newest first. A day lists the items on it plus the open items that started there and were
    /// carried on (shown as "→ carried"). Today is left out: it has its own tab.
    /// </summary>
    public static IReadOnlyList<HistoryDay> History(IEnumerable<Item> items, DateOnly today, string? search)
    {
        var all = items.Where(i => i.DeletedUtc is null && Matches(i, search)).ToList();
        var days = all.Select(i => i.Day).Concat(all.Select(i => i.OriginDay)).Where(d => d < today).Distinct().OrderDescending();

        return days.Select(day =>
        {
            var on = all.Where(i => i.Day == day).OrderBy(i => i.SortOrder).ToList();
            var carried = all.Where(i => i.OriginDay == day && i.Day != day).OrderBy(i => i.SortOrder).ToList();
            return new HistoryDay(day, on, carried);
        }).Where(d => d.Items.Count + d.CarriedOn.Count > 0).ToList();
    }

    /// <summary>
    /// The stand-up for <paramref name="today"/>: done on the previous working day (Friday on a Monday), planned
    /// for today, and every current blocker. Built from tracker data only; nothing is sent anywhere.
    /// </summary>
    public static Standup BuildStandup(IEnumerable<Item> items, DateOnly today)
    {
        var all = items.Where(i => i.DeletedUtc is null).ToList();
        var previous = TrackerDays.PreviousWorkday(today);

        var yesterday = all.Where(i => i.Status == ItemStatus.Done && i.Day == previous).OrderBy(i => i.SortOrder).Select(Line).ToList();
        var planned = all.Where(i => i.Day == today && i.Status is ItemStatus.Todo or ItemStatus.Doing)
            .OrderBy(i => i.Status == ItemStatus.Doing ? 0 : 1).ThenBy(i => i.Priority ?? 9).ThenBy(i => i.SortOrder).Select(Line).ToList();
        var blockers = all.Where(i => i.Status == ItemStatus.Blocked && i.Day <= today)
            .OrderBy(i => i.OriginDay).Select(i => BlockerLine(i, today)).ToList();

        return new Standup(today, previous, yesterday, planned, blockers);
    }

    // The key is added only when the title does not already say it ("Review PAY-1423 refund flow").
    private static string Line(Item item) => MentionsKey(item) ? item.Title : $"{item.Title} ({item.TicketKey})";

    private static bool MentionsKey(Item item) =>
        item.TicketKey is null || item.Title.Contains(item.TicketKey, StringComparison.OrdinalIgnoreCase);

    private static string BlockerLine(Item item, DateOnly today)
    {
        var age = TrackerDays.Age(item.OriginDay, today);
        var text = MentionsKey(item) ? item.Title : $"{item.TicketKey} — {item.Title}";
        if (item.BlockedNote is { } note)
        {
            text += $": {note}";
        }

        return age > 0 ? $"{text} ({age} {(age == 1 ? "day" : "days")})" : text;
    }
}

/// <summary>One day in History.</summary>
/// <param name="Day">The local day.</param>
/// <param name="Items">Items whose day is this day.</param>
/// <param name="CarriedOn">Items that started this day and are on a later day now.</param>
public sealed record HistoryDay(DateOnly Day, IReadOnlyList<Item> Items, IReadOnlyList<Item> CarriedOn)
{
    public int Done => Items.Count(i => i.Status == ItemStatus.Done);

    public int Blocked => Items.Count(i => i.Status == ItemStatus.Blocked);

    /// <summary>Not finished on that day: still open there, or carried to a later day.</summary>
    public int Carried => Items.Count(i => i.Status is ItemStatus.Todo or ItemStatus.Doing) + CarriedOn.Count;

    public int Total => Items.Count + CarriedOn.Count;
}

/// <summary>Stand-up sections. <see cref="ToMarkdown"/> and <see cref="ToSlack"/> give the two copy formats.</summary>
public sealed record Standup(DateOnly Day, DateOnly PreviousDay, IReadOnlyList<string> Yesterday, IReadOnlyList<string> Today, IReadOnlyList<string> Blockers)
{
    /// <summary>"Yesterday" heading text: "Friday" on a Monday.</summary>
    public string YesterdayTitle => Day.DayNumber - PreviousDay.DayNumber == 1 ? "Yesterday" : PreviousDay.ToString("dddd", CultureInfo.InvariantCulture);

    public string ToMarkdown() => Format(heading: t => $"### {t}", bullet: "- ");

    /// <summary>Slack's mrkdwn: bold with single asterisks, bullets as "•".</summary>
    public string ToSlack() => Format(heading: t => $"*{t}*", bullet: "• ");

    private string Format(Func<string, string> heading, string bullet)
    {
        var text = new StringBuilder();
        Section(YesterdayTitle, Yesterday);
        Section("Today", Today);
        Section("Blockers", Blockers);
        return text.ToString().TrimEnd() + "\n";

        // DEV NOTE: a local function (a function declared inside a method) can use the method's variables, like a
        // closure in Go or TS, but is compiled as a normal method.
        void Section(string title, IReadOnlyList<string> lines)
        {
            text.Append(heading(title)).Append('\n');
            if (lines.Count == 0)
            {
                text.Append(bullet).Append("Nothing").Append('\n');
            }

            foreach (var line in lines)
            {
                text.Append(bullet).Append(line).Append('\n');
            }

            text.Append('\n');
        }
    }

    /// <summary>Parses text edited in the stand-up box back into sections (headings start with "#" or are wrapped in "*").</summary>
    public static Standup Parse(string text, DateOnly day, DateOnly previousDay)
    {
        var sections = new List<(string Title, List<string> Lines)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('#') || (line.Length > 2 && line[0] == '*' && line[^1] == '*' && !line.StartsWith("* ", StringComparison.Ordinal)))
            {
                sections.Add((line.Trim('#', '*', ' '), []));
            }
            else if (sections.Count > 0)
            {
                sections[^1].Lines.Add(line.TrimStart('-', '•', '*', ' '));
            }
        }

        List<string> Get(int i) => i < sections.Count ? sections[i].Lines.Where(l => l != "Nothing").ToList() : [];
        return new Standup(day, previousDay, Get(0), Get(1), Get(2));
    }
}
