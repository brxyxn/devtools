using DevTools.AI;
using Microsoft.Extensions.AI;
using static DevTools.Tests.Shared.ScriptedChatClient;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// The v1.0.0 spec's happy path (type a capture → three cards → Undo one → that item reverts), and the v1.10.0
/// Assistant: a follow-up that refers to the earlier message, and the drawer in a narrow window.
/// </summary>
[Collection(AppCollection.Name)]
public class TrackerHappyPathTests(AppFixture app)
{
    [Fact]
    public async Task A_typed_capture_becomes_three_cards_and_undo_reverts_one_item()
    {
        app.Model.Script = _ =>
        [
            Calls(
                (TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Refund flow", ["ticketKey"] = "PAY-1423", ["status"] = "doing" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Alert noise", ["ticketKey"] = "OPS-88", ["status"] = "blocked", ["blockedNote"] = "infra rotates creds" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = "Call Ana", ["due"] = "14:00" })),
            Say("Added three items."),
        ];
        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        await Expect(page.Locator(".model-chip")).ToContainTextAsync("Claude · claude-test");

        const string text = "started PAY-1423, OPS-88 blocked until infra rotates creds, call Ana at 2pm";
        await page.Locator("#capture-input").FillAsync(text);
        await page.Keyboard.PressAsync("Enter");

        // DEV NOTE: every E2E test shares one app, one database and so one day, and since v1.10 the panel shows the
        // whole day's conversation. So assertions find this test's own message by its text and its own rows by title,
        // never "all cards" or "all of today's rows": those counts depend on which tests ran first (the v1.11.0
        // release failed on exactly that). Like scoping a Go test to t.TempDir() instead of a shared folder.
        var message = page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = text });
        var cards = message.Locator("[data-fn=create_item]");
        await Expect(cards).ToHaveCountAsync(3);
        await Expect(message).ToContainTextAsync("Done — 3 changes");
        var rows = page.Locator("[data-view=today] :is([data-item][data-title='Refund flow'], [data-item][data-title='Alert noise'], [data-item][data-title='Call Ana'])");
        await Expect(rows).ToHaveCountAsync(3);
        await Expect(page.Locator("[data-item][data-title='Alert noise']")).ToHaveAttributeAsync("data-status", "Blocked");

        await cards.Nth(1).Locator("[data-act=undo]").ClickAsync();

        await Expect(page.Locator("[data-item][data-title='Alert noise']")).ToHaveCountAsync(0);
        await Expect(rows).ToHaveCountAsync(2);
        await Expect(cards.Nth(1)).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-undone"));

        // Redo brings it back, as the card now offers.
        await cards.Nth(1).Locator("[data-act=redo]").ClickAsync();
        await Expect(page.Locator("[data-item][data-title='Alert noise']")).ToHaveCountAsync(1);
        await app.WaitForCapturesIdleAsync();
    }

    [Fact]
    public async Task The_assistant_panel_follows_new_answers_to_the_bottom()
    {
        app.Model.Script = _ => [Say(string.Join(' ', Enumerable.Repeat("A long answer that fills the rail.", 12)))];
        var page = await app.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 520); // short, so a few answers overflow the rail
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);

        var rail = page.Locator("#assistant-body");
        for (var i = 1; i <= 4; i++)
        {
            // Found by its own text, not by "count before + 1": other tests' messages are in the same day.
            var text = $"rail scroll check {i}";
            await page.Locator("#capture-input").FillAsync(text);
            await page.Keyboard.PressAsync("Enter");
            await Expect(rail.Locator(".capture-msg").Filter(new() { HasText = text })).ToContainTextAsync("fills the rail");
            await Expect(page.Locator("#send-capture")).ToBeVisibleAsync(); // finished before the next one is sent
        }

        // Overflowing, and scrolled to the newest message.
        Assert.True(await rail.EvaluateAsync<bool>("el => el.scrollHeight > el.clientHeight"));
        // Polls rather than reading once, so the last render has time to land; 15 s like every other wait here.
        await page.WaitForFunctionAsync(
            "() => { const el = document.getElementById('assistant-body'); return el.scrollHeight - el.scrollTop - el.clientHeight <= 2; }",
            null, new() { Timeout = 15_000 });
        await app.WaitForCapturesIdleAsync();
    }

    [Fact]
    public async Task A_follow_up_refers_to_the_earlier_message_and_the_panel_ends_at_the_bottom()
    {
        const string title = "Review Ana rate limiter PR e2e";
        // The fake model only knows what "it" is if the earlier exchange is in the request, as a real model would.
        app.Model.Script = messages =>
        {
            var newest = messages.Last(m => m.Role == ChatRole.User).Text;
            if (newest.StartsWith("add a task", StringComparison.Ordinal))
            {
                return [Call(TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = title }), Say("Added the review.")];
            }

            // Since v1.11 the earlier action is a real call (FunctionCallContent), as the tool loop sends it, not text.
            var remembered = messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
                .Any(c => c.Arguments?.Values.Any(v => v?.ToString()?.Contains(title, StringComparison.Ordinal) == true) == true);
            var line = messages[0].Text.Split('\n').FirstOrDefault(l => l.Contains(title, StringComparison.Ordinal));
            return remembered && line is not null
                ? [Call(TrackerFunctions.UpdateItem, new() { ["id"] = line.Split('|')[0].Trim(), ["priority"] = 1 }), Say("Made the review P1.")]
                : [Say("Which item do you mean?")];
        };
        var page = await app.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 600);
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        var body = page.Locator("#assistant-body");

        await page.Locator("aside.tr-rail #capture-input").FillAsync("add a task to review Ana's rate limiter PR");
        await page.Keyboard.PressAsync("Enter");
        await Expect(body.Locator(".capture-msg").Filter(new() { HasText = "add a task to review Ana's rate limiter PR" })).ToContainTextAsync("Added the review.");
        // The answer's text shows before the capture is stored as finished, and until then Send is Stop and Mod+Enter
        // is ignored on purpose (one reply at a time, v1.11.0). Under load the follow-up was pressed in that gap.
        await Expect(page.Locator("#send-capture")).ToBeVisibleAsync();

        await page.Locator("#capture-input").FillAsync("make it P1");
        await page.Keyboard.PressAsync("ControlOrMeta+Enter");
        await Expect(body.Locator(".capture-msg").Filter(new() { HasText = "make it P1" })).ToContainTextAsync("Made the review P1.");

        // The same item changed; no second one was created.
        var row = page.Locator($"[data-view=today] [data-item][data-title='{title}']");
        await Expect(row).ToHaveCountAsync(1);
        await Expect(row.Locator(".prio")).ToHaveTextAsync("P1");
        // Newest message at the bottom, and the panel scrolled to it.
        await Expect(body.Locator(".capture-msg").Last.Locator(".msg-user")).ToHaveTextAsync("make it P1");
        await page.WaitForFunctionAsync(
            "() => { const el = document.getElementById('assistant-body'); return el.scrollHeight - el.scrollTop - el.clientHeight <= 2; }",
            null, new() { Timeout = 15_000 });
        await app.WaitForCapturesIdleAsync();
    }

    [Fact]
    public async Task At_375_px_the_assistant_is_a_drawer_opened_by_the_button_mod_j_and_slash()
    {
        var page = await app.NewPageAsync();
        await page.SetViewportSizeAsync(375, 812);
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        var panel = page.Locator("aside.tr-rail");
        var fab = page.Locator("#assistant-fab");

        await Expect(panel).Not.ToBeInViewportAsync();
        await Expect(fab).ToBeVisibleAsync();

        await fab.ClickAsync();
        await Expect(panel).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));
        await Expect(panel).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator("#capture-input")).ToBeFocusedAsync();

        // Esc closes it (nothing else is open).
        await page.Keyboard.PressAsync("Escape");
        await Expect(panel).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));

        // Mod+J opens it, and again closes it.
        await page.Keyboard.PressAsync("ControlOrMeta+j");
        await Expect(panel).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));
        await page.Keyboard.PressAsync("ControlOrMeta+j");
        await Expect(panel).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));

        // "/" opens it and puts the cursor in the composer.
        await page.Locator("[data-view=today] h2").ClickAsync();
        await page.Keyboard.PressAsync("/");
        await Expect(panel).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));
        await Expect(page.Locator("#capture-input")).ToBeFocusedAsync();
        await Expect(page.Locator("#capture-input")).ToHaveValueAsync("");

        // The × in the drawer's head closes it.
        await panel.Locator(".close-drawer").ClickAsync();
        await Expect(panel).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-open"));
    }
}
