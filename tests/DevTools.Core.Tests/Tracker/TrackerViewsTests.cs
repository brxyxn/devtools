using DevTools.Core.Tracker;

namespace DevTools.Core.Tests.Tracker;

public class TrackerViewsTests
{
    private static readonly DateOnly _thursday = new(2026, 12, 3);
    private static readonly DateOnly _wednesday = new(2026, 12, 2);

    private static Item Item(string title, DateOnly day, ItemStatus status = ItemStatus.Todo, string? key = null, int sort = 0, DateOnly? origin = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Day = day,
        OriginDay = origin ?? day,
        Status = status,
        TicketKey = key,
        SortOrder = sort,
    };

    [Fact]
    public void Status_grouping_orders_doing_todo_blocked_done()
    {
        var groups = TrackerViews.Group(
            [Item("a", _thursday, ItemStatus.Done), Item("b", _thursday, ItemStatus.Blocked), Item("c", _thursday), Item("d", _thursday, ItemStatus.Doing)],
            TodayGrouping.ByStatus);

        Assert.Equal(["d", "c", "b", "a"], groups.SelectMany(g => g.Items).Select(i => i.Title));
    }

    [Fact]
    public void Standup_uses_the_previous_workday_today_and_blockers()
    {
        var items = new[]
        {
            Item("Release notes", _wednesday, ItemStatus.Done),
            Item("Not finished yesterday", _wednesday),
            Item("Review PAY-1423 refund flow", _thursday, ItemStatus.Doing, key: "PAY-1423"),
            Item("Fix alert noise", _thursday, key: "OPS-88", sort: 1),
            Item("Rotate creds", _thursday, ItemStatus.Blocked, origin: new DateOnly(2026, 12, 1)),
        };

        var standup = TrackerViews.BuildStandup(items, _thursday);

        Assert.Equal(["Release notes"], standup.Yesterday);
        Assert.Equal(["Review PAY-1423 refund flow", "Fix alert noise (OPS-88)"], standup.Today); // no duplicated key
        Assert.Equal(["Rotate creds (2 days)"], standup.Blockers);
        Assert.StartsWith("### Yesterday\n- Release notes", standup.ToMarkdown(), StringComparison.Ordinal);
        Assert.Contains("*Blockers*\n• Rotate creds (2 days)", standup.ToSlack(), StringComparison.Ordinal);
    }

    [Fact]
    public void Monday_standup_covers_friday()
    {
        var monday = new DateOnly(2026, 12, 7);
        var standup = TrackerViews.BuildStandup([Item("Friday work", new DateOnly(2026, 12, 4), ItemStatus.Done)], monday);

        Assert.Equal("Friday", standup.YesterdayTitle);
        Assert.Equal(["Friday work"], standup.Yesterday);
    }

    [Fact]
    public void History_search_matches_titles_keys_and_tags()
    {
        var tagged = Item("Deploy", _wednesday);
        tagged.Tags = ["infra"];
        var items = new[] { tagged, Item("Refund", _wednesday, key: "PAY-9"), Item("Lunch", _wednesday) };

        Assert.Equal(["Deploy"], TrackerViews.History(items, _thursday, "infra").Single().Items.Select(i => i.Title));
        Assert.Equal(["Refund"], TrackerViews.History(items, _thursday, "pay-9").Single().Items.Select(i => i.Title));
        Assert.Empty(TrackerViews.History(items, _thursday, "nothing"));
    }
}
