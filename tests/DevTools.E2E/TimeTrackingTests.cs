using DevTools.Core.Tracker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// v1.15.0: switch time tracking on in Settings, set a task Doing, see its running chip, edit it to 1h, find it in the
/// report's today column; switching off hides the chips and the Time tab.
/// </summary>
[Collection(AppCollection.Name)]
public class TimeTrackingTests(AppFixture app)
{
    [Fact]
    public async Task Switch_on_doing_starts_the_chip_edit_to_1h_shows_in_the_report_and_switch_off_hides_it()
    {
        // Every E2E test shares one database: this test finds its own row by title and switches tracking off again.
        var title = $"Time tracking check {Guid.NewGuid():N}"[..30];
        var tracker = app.Services.GetRequiredService<TrackerService>();
        await tracker.CreateAsync(new NewItem(title), TestContext.Current.CancellationToken);
        var page = await app.NewPageAsync();
        try
        {
            await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
            var row = page.Locator($"[data-view=today] [data-item][data-title='{title}']");
            await Expect(row).ToHaveCountAsync(1);
            await Expect(row.Locator(".time-chip")).ToHaveCountAsync(0);

            // Settings → Time tracking → Track time per task.
            await page.GetByRole(AriaRole.Button, new() { Name = "Settings" }).First.ClickAsync();
            await Expect(page.Locator("#set-time")).ToContainTextAsync("Counts while a task or ticket is Doing.");
            await page.Locator("#set-time label.switch").ClickAsync();
            await Expect(page.Locator("#time-tracking")).ToBeCheckedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(page.Locator(".tabs .tab[data-tab=Time]")).ToBeVisibleAsync();

            // To do → Doing with the status circle: the clock starts with no other action.
            await row.Locator(".st").ClickAsync();
            await Expect(row).ToHaveAttributeAsync("data-status", "Doing");
            var chip = row.Locator(".time-chip");
            await Expect(chip).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-running"));
            await Expect(chip).ToContainTextAsync("<1m");

            // Edit it to 1h: click the chip, type, Enter.
            await chip.ClickAsync();
            var day = page.Locator(".time-pop #time-day");
            await Expect(day).ToBeFocusedAsync();
            await day.FillAsync("1h");
            await day.PressAsync("Enter");
            await Expect(page.Locator(".time-pop")).ToHaveCountAsync(0);
            await Expect(chip).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\s*1h\s*$"));
            await Expect(page.Locator(".toast").Filter(new() { HasText = $"Time on “{title}” set to 1h" })).ToBeVisibleAsync();

            // The report: the row's today column has the hour.
            await page.Locator(".tabs .tab[data-tab=Time]").ClickAsync();
            var reportRow = page.Locator("#time-table tbody tr").Filter(new() { HasText = title });
            await Expect(reportRow.Locator("td.t-day.is-today")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\s*1h\s*$"));
            await Expect(reportRow.Locator("td.t-total")).ToContainTextAsync("1h");

            // Off: chips and the tab go; the time is kept.
            await page.GetByRole(AriaRole.Button, new() { Name = "Settings" }).First.ClickAsync();
            await page.Locator("#set-time label.switch").ClickAsync();
            await Expect(page.Locator("#time-tracking")).Not.ToBeCheckedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(page.Locator(".tabs .tab[data-tab=Time]")).ToHaveCountAsync(0);
            await Expect(page.Locator("[data-view=today]")).ToBeVisibleAsync();
            await Expect(row.Locator(".time-chip")).ToHaveCountAsync(0);
            var id = Guid.Parse((await row.GetAttributeAsync("data-item"))!);
            Assert.Equal(60, TimeMath.WholeMinutes((await tracker.ItemTimesAsync([id], tracker.Today, TestContext.Current.CancellationToken))[id].Total));
        }
        finally
        {
            await tracker.SetTimeTrackingAsync(false, TestContext.Current.CancellationToken);
        }
    }
}
