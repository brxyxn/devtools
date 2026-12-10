using Bunit;
using DevTools.Core.Tracker;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Tracker;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace DevTools.UI.Tests;

/// <summary>v1.15.0 time tracking on the page: chips, Edit time, the Done toast, the Time tab and the Settings switch.</summary>
public class TimeTrackingTests : ShellTestContext
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private TrackerService Tracker => Services.GetRequiredService<TrackerService>();

    private void SwitchOn() => Settings.Values[TrackerSettingKeys.TimeTracking] = true;

    // An item that was Doing for `minutes` and is now in `status`.
    private async Task<Item> WorkedAsync(string title, int minutes, ItemStatus status, int? estimate = null, string? key = null)
    {
        var item = (await Tracker.CreateAsync(new NewItem(title, TicketKey: key, EstimateMinutes: estimate), Ct)).After;
        await Tracker.SetStatusAsync(item.Id, ItemStatus.Doing, ct: Ct);
        Clock.Advance(TimeSpan.FromMinutes(minutes));
        return status == ItemStatus.Doing ? item : (await Tracker.SetStatusAsync(item.Id, status, ct: Ct)).After;
    }

    private static string Chip(IRenderedComponent<MainLayout> layout, Item item) =>
        layout.Find($"[data-time-chip='{item.Id}']").TextContent.Trim();

    [Fact]
    public async Task Nothing_is_shown_while_the_switch_is_off()
    {
        await Tracker.CreateAsync(new NewItem("Pair with Sam", Status: ItemStatus.Doing), Ct);
        var layout = RenderShell<TrackerPage>();

        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("[data-item]")));
        Assert.Empty(layout.FindAll(".time-chip"));
        Assert.Empty(layout.FindAll("#tracked-today"));
        Assert.DoesNotContain(layout.FindAll(".tabs .tab"), t => t.GetAttribute("data-tab") == "Time");
        Assert.Empty(TrackerStore.TimeEntries);

        // Edit time does nothing, and the editor has no Estimate field.
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Next));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.EditTime));
        Assert.Empty(layout.FindAll(".time-pop"));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Edit));
        layout.WaitForAssertion(() => layout.Find("#edit-title"));
        Assert.Empty(layout.FindAll("#edit-estimate"));
    }

    [Fact]
    public async Task Chips_show_running_paused_over_and_beaten_states_with_the_formats_and_hover_text()
    {
        SwitchOn();
        var paused = await WorkedAsync("Review Ana's PR for the rate limiter", 65, ItemStatus.Todo, estimate: 30);
        var beaten = await WorkedAsync("Bump Npgsql to 10.0.1", 40, ItemStatus.Done, estimate: 60, key: "PLAT-310");
        var standup = await WorkedAsync("Stand-up", 15, ItemStatus.Done);
        var running = await WorkedAsync("Pair with Sam on the outbox retry policy", 35, ItemStatus.Doing);
        var fresh = (await Tracker.CreateAsync(new NewItem("Write ADR"), Ct)).After;
        var layout = RenderShell<TrackerPage>();

        layout.WaitForAssertion(() => Assert.Equal(4, layout.FindAll(".time-chip").Count));
        Assert.Empty(layout.FindAll($"[data-time-chip='{fresh.Id}']")); // no time yet: no chip

        var runningChip = layout.Find($"[data-time-chip='{running.Id}']");
        Assert.Contains("is-running", runningChip.ClassList);
        Assert.NotNull(runningChip.QuerySelector(".time-dot"));
        Assert.Equal("35m", Chip(layout, running));
        Assert.Equal("Today 35m · Total 35m", runningChip.GetAttribute("data-tip"));

        var pausedChip = layout.Find($"[data-time-chip='{paused.Id}']");
        Assert.Equal(["time-chip", "is-over"], pausedChip.ClassList);
        Assert.Equal("1h 5m / 30m", Chip(layout, paused));
        Assert.Equal("Today 1h 5m · Total 1h 5m · Estimate 30m", pausedChip.GetAttribute("data-tip"));

        Assert.Contains("is-beaten", layout.Find($"[data-time-chip='{beaten.Id}']").ClassList);
        Assert.Equal("40m / 1h ✓", Chip(layout, beaten));
        Assert.Equal("15m", Chip(layout, standup));
        Assert.Equal("2h 35m tracked", layout.Find("#tracked-today").TextContent);

        // The running chip follows the clock once a minute.
        Clock.Advance(TimeSpan.FromMinutes(50));
        await layout.InvokeAsync(() => Tracker.SetStatusAsync(fresh.Id, ItemStatus.Blocked, ct: Ct)); // any change refreshes at once
        layout.WaitForAssertion(() => Assert.Equal("1h 25m", Chip(layout, running)));
    }

    [Fact]
    public async Task Edit_time_validates_saves_a_correction_and_undo_takes_it_back()
    {
        SwitchOn();
        var item = await WorkedAsync("Fix flaky checkout E2E test", 20, ItemStatus.Doing, estimate: 240, key: "PAY-1423");
        var layout = RenderShell<TrackerPage>();
        layout.WaitForAssertion(() => Assert.Equal("20m / 4h", Chip(layout, item)));

        layout.Find($"[data-time-chip='{item.Id}']").Click();

        var pop = layout.Find(".time-pop");
        Assert.Contains("Time on Fix flaky checkout E2E test", pop.TextContent);
        Assert.Equal("20m", layout.Find("#time-day").GetAttribute("value"));
        Assert.Equal("4h", layout.Find("#time-estimate").GetAttribute("value"));
        Assert.Contains("running", pop.QuerySelector(".time-pop-side.is-running")!.TextContent);
        Assert.Equal("20m of 4h · 3h 40m left", layout.Find("#time-progress").TextContent);
        Assert.Equal("Total 20m across 1 day", layout.Find("#time-total").TextContent);
        Assert.Contains("09:00 – now", layout.Find(".time-pop-sessions").TextContent);

        layout.Find("#time-day").Input("an hour-ish");
        Assert.Equal("Use 1h 30m, 90m or 1:30", layout.Find(".time-pop-error").TextContent);
        Assert.True(layout.Find("#time-save").HasAttribute("disabled"));

        layout.Find("#time-day").Input("1h 24m");
        Assert.Empty(layout.FindAll(".time-pop-error"));
        Assert.Equal("1h 24m of 4h · 2h 36m left", layout.Find("#time-progress").TextContent);
        layout.Find("#time-day").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        layout.WaitForAssertion(() => Assert.Equal("1h 24m / 4h", Chip(layout, item)));
        Assert.Empty(layout.FindAll(".time-pop"));
        var toast = layout.Find(".toast");
        Assert.Contains("Time on “Fix flaky checkout E2E test” set to 1h 24m", toast.TextContent);

        toast.QuerySelector("button.btn")!.Click(); // Undo
        layout.WaitForAssertion(() => Assert.Equal("20m / 4h", Chip(layout, item)));
        Assert.DoesNotContain(TrackerStore.TimeEntries, e => e.Kind == TimeEntryKind.Correction);
    }

    [Fact]
    public async Task T_opens_edit_time_for_the_selected_row_and_esc_and_the_estimate_field_work()
    {
        SwitchOn();
        var item = await WorkedAsync("Write the report", 10, ItemStatus.Todo);
        var layout = RenderShell<TrackerPage>();
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll(".time-chip")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Next));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.EditTime));
        layout.WaitForAssertion(() => layout.Find(".time-pop"));

        layout.Find("#time-estimate").Input("0");
        Assert.True(layout.Find("#time-save").HasAttribute("disabled")); // 0 is not an estimate; empty is "none"
        layout.Find("#time-estimate").Input("1:30");
        layout.Find("#time-save").Click();

        layout.WaitForAssertion(() => Assert.Equal("10m / 1h 30m", Chip(layout, item)));
        Assert.Equal(90, (await Tracker.GetAsync(item.Id, Ct))!.EstimateMinutes);
        Assert.Contains("Estimate for “Write the report” set to 1h 30m", layout.Find(".toast").TextContent);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.EditTime));
        layout.WaitForAssertion(() => layout.Find(".time-pop"));
        layout.Find("#time-day").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(layout.FindAll(".time-pop"));

        // The item editor's Estimate field.
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Edit));
        layout.WaitForAssertion(() => Assert.Equal("1h 30m", layout.Find("#edit-estimate").GetAttribute("value")));
        layout.Find("#edit-estimate").Change("2h");
        layout.Find("#edit-save").Click();
        layout.WaitForAssertion(() => Assert.Equal(120, Tracker.GetAsync(item.Id, Ct).Result!.EstimateMinutes));
    }

    [Fact]
    public async Task Marking_an_item_with_an_estimate_done_says_how_it_went()
    {
        SwitchOn();
        var bump = await WorkedAsync("Bump Npgsql to 10.0.1", 40, ItemStatus.Doing, estimate: 60);
        var plain = await WorkedAsync("Stand-up", 15, ItemStatus.Doing);
        var layout = RenderShell<TrackerPage>();
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".time-chip").Count));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Next));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Next));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.MarkDone));
        layout.WaitForAssertion(() => Assert.Equal("Done", layout.Find($"[data-item='{plain.Id}']").GetAttribute("data-status")));
        Assert.Empty(layout.FindAll(".toast")); // nothing for an item without an estimate

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Previous));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.MarkDone));

        layout.WaitForAssertion(() => Assert.Contains("Done in 55m — 5m under your 1h estimate", layout.Find(".toast").TextContent));
        Assert.Contains("is-ok", layout.Find(".toast").ClassList);
        Assert.Equal("5m under", layout.Find(".toast .toast-hl").TextContent);
        Assert.Equal("55m / 1h ✓", Chip(layout, bump));
    }

    [Fact]
    public async Task The_time_tab_shows_the_week_with_totals_today_highlighted_week_navigation_and_an_empty_week()
    {
        SwitchOn();
        var fix = await WorkedAsync("Fix flaky checkout E2E test", 84, ItemStatus.Doing, estimate: 240, key: "PAY-1423");
        var bump = await WorkedAsync("Bump Npgsql to 10.0.1", 40, ItemStatus.Done, estimate: 60);
        await Tracker.SetTimeAsync(fix.Id, Tracker.Today.AddDays(-2), 30, Ct); // Monday
        var layout = RenderShell<TrackerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.ShowTime));

        layout.WaitForAssertion(() => Assert.Equal("This week", layout.Find("#week-title").TextContent));
        Assert.Equal("30 Nov – 6 Dec", layout.Find("#week-range").TextContent);
        Assert.Equal("3h 14m tracked · 2 items · beat 1 of 1 estimates", layout.Find("#time-summary").TextContent);
        var rows = layout.FindAll("#time-table tbody tr");
        Assert.Equal([fix.Id.ToString(), bump.Id.ToString()], rows.Select(r => r.GetAttribute("data-row")));
        Assert.Equal(["30m", "", "2h 4m", "", "", "", ""], rows[0].QuerySelectorAll("td.t-day").Select(c => c.TextContent.Trim()));
        Assert.Equal("2h 34m / 4h", rows[0].QuerySelector("td.t-total")!.TextContent.Trim());
        Assert.Contains("PAY-1423", rows[0].QuerySelector(".chip")!.TextContent);
        Assert.Equal("40m / 1h ✓", rows[1].QuerySelector("td.t-total")!.TextContent.Trim());
        Assert.Contains("is-beaten", rows[1].QuerySelector("td.t-total")!.ClassList);
        Assert.Contains("is-today", layout.FindAll("#time-table thead th")[3].ClassList); // Wed 2
        Assert.Equal("Wed 2", layout.FindAll("#time-table thead th")[3].TextContent);
        Assert.Equal("3h 14m", layout.Find("#time-week-total").TextContent);
        Assert.True(layout.Find("#week-next").HasAttribute("disabled"));

        // A cell opens Edit time for that day.
        rows[0].QuerySelectorAll(".t-cell")[0].Click();
        layout.WaitForAssertion(() => Assert.Equal("30m", layout.Find("#time-day").GetAttribute("value")));
        Assert.Contains("Mon 30", layout.Find(".time-pop").TextContent);
        layout.Find("#time-day").Input("45m");
        layout.Find("#time-save").Click();
        layout.WaitForAssertion(() => Assert.Equal("45m", layout.FindAll("#time-table tbody tr")[0].QuerySelectorAll("td.t-day")[0].TextContent.Trim()));

        layout.Find("#week-prev").Click();
        layout.WaitForAssertion(() => Assert.Equal("Last week", layout.Find("#week-title").TextContent));
        Assert.Contains("Nothing tracked this week", layout.Find("#time-empty").TextContent);
        Assert.Contains("Time counts while a task is Doing.", layout.Find("#time-empty").TextContent);
        layout.Find("#week-this").Click();
        layout.WaitForAssertion(() => Assert.Equal("This week", layout.Find("#week-title").TextContent));
    }

    [Fact]
    public async Task The_settings_switch_shows_the_tab_and_starts_clocks_and_off_hides_them_and_keeps_the_time()
    {
        var item = (await Tracker.CreateAsync(new NewItem("Rotate staging DB credentials", Status: ItemStatus.Doing), Ct)).After;
        var layout = RenderShell<TrackerPage>();
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("[data-item]")));

        await layout.InvokeAsync(() => Shell.Open(ShellOverlay.Settings, "time"));
        var section = layout.Find("#set-time");
        Assert.Contains("Counts while a task or ticket is Doing.", section.TextContent);
        Assert.Contains("Track time per task", section.TextContent);
        Assert.False(layout.Find("#time-tracking").HasAttribute("checked"));

        layout.Find("#time-tracking").Change(true);
        layout.WaitForAssertion(() => Assert.Contains(layout.FindAll(".tabs .tab"), t => t.GetAttribute("data-tab") == "Time"));
        Assert.Single(TrackerStore.TimeEntries, e => e.IsRunning && e.ItemId == item.Id);
        layout.WaitForAssertion(() => Assert.Equal("<1m", Chip(layout, item)));
        Clock.Advance(TimeSpan.FromMinutes(12));

        layout.Find("#time-tracking").Change(false);
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".time-chip")));
        Assert.DoesNotContain(layout.FindAll(".tabs .tab"), t => t.GetAttribute("data-tab") == "Time");
        Assert.DoesNotContain(TrackerStore.TimeEntries, e => e.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(12), (await Tracker.ItemTimesAsync([item.Id], Tracker.Today, Ct))[item.Id].Total);
    }
}
