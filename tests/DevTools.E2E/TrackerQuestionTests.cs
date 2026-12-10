using System.Text.Json;
using DevTools.AI;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using static DevTools.Tests.Shared.ScriptedChatClient;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// v1.12.0: an unclear message gets follow-up questions, asked one at a time. Answered with a click and with the
/// keyboard (↑ from the empty composer, ↑/↓, Enter), the same capture continues and creates the item; Esc cancels the
/// questions and puts the text back.
/// </summary>
[Collection(AppCollection.Name)]
public class TrackerQuestionTests(AppFixture app)
{
    private static Turn Ask(params (string Question, string[] Options)[] questions) =>
        Call(TrackerFunctions.AskUser, new()
        {
            ["questions"] = JsonSerializer.SerializeToElement(questions.Select(q => new { question = q.Question, options = q.Options.Select(o => new { label = o }) })),
        });

    [Fact]
    public async Task Two_questions_answered_by_click_and_keyboard_end_in_a_created_item()
    {
        const string text = "add a ticket for the payment retries bug question-e2e and start it";
        app.Model.Script = messages => messages.Last(m => m.Role == ChatRole.User).Text == text
            ?
            [
                Ask(("Which project should the ticket go in?", ["PAY", "PLAT", "No ticket key"]), ("What priority?", ["P1", "P2", "P3"])),
                Call(TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Payment retries bug question-e2e", ["ticketKey"] = "PAY-1500", ["priority"] = 2, ["status"] = "doing" }),
                Say("Created PAY-1500 and started it."),
            ]
            : [Say("Ok.")];

        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        await page.Locator("#capture-input").FillAsync(text);
        await page.Keyboard.PressAsync("Enter");

        var card = page.Locator("#question-card");
        // Its own message by text: the panel shows the whole day, shared with the other E2E tests.
        var message = page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = text });
        await Expect(card).ToContainTextAsync("Question 1 of 2");
        await Expect(message).ToContainTextAsync("I have 2 quick questions before I change anything.");
        await Expect(page.Locator("#answer-note")).ToContainTextAsync("Answering question 1 of 2");
        await Expect(page.Locator("#capture-input")).ToHaveAttributeAsync("placeholder", "Type your own answer…");

        // Question 1: a click.
        await card.Locator(".opt", new() { HasText = "PAY" }).ClickAsync();
        await Expect(card).ToContainTextAsync("Question 2 of 2");
        await Expect(page.Locator("[data-answer='0']")).ToContainTextAsync("PAY");

        // Question 2: keyboard only. ↑ from the empty composer lands on the last option, ↑ moves to P2, Enter picks.
        await page.Locator("#capture-input").FocusAsync();
        await page.Keyboard.PressAsync("ArrowUp");
        await Expect(card.Locator(".opt", new() { HasText = "P3" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ArrowUp");
        await Expect(card.Locator(".opt", new() { HasText = "P2" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");

        var row = page.Locator("[data-view=today] [data-item][data-title='Payment retries bug question-e2e']");
        await Expect(row).ToHaveCountAsync(1);
        await Expect(row).ToHaveAttributeAsync("data-status", "Doing");
        await Expect(message).ToContainTextAsync("Created PAY-1500 and started it.");
        await Expect(page.Locator("[data-answer='1']")).ToContainTextAsync("P2");
        await Expect(card).ToHaveCountAsync(0);
        await Expect(page.Locator("#answer-note")).ToHaveCountAsync(0);

        // The tests share one database: drop the item so other tests that count today's rows are unaffected.
        var tracker = app.Services.GetRequiredService<TrackerService>();
        var created = (await tracker.DayAsync(tracker.Today, TestContext.Current.CancellationToken)).Single(i => i.Title == "Payment retries bug question-e2e");
        await tracker.DeleteAsync(created.Id, TestContext.Current.CancellationToken);
        await app.WaitForCapturesIdleAsync();
    }

    [Fact]
    public async Task Esc_cancels_the_questions_and_the_text_returns_to_the_composer()
    {
        const string text = "close the login one question-e2e";
        app.Model.Script = messages => messages.Last(m => m.Role == ChatRole.User).Text == text
            ? [Ask(("Which item do you mean?", ["Fix login bug", "Fix login test"]))]
            : [Say("Ok.")];

        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        await page.Locator("#capture-input").FillAsync(text);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#question-card")).ToBeVisibleAsync();

        await page.Locator("#capture-input").FillAsync("half an answer");
        await page.Keyboard.PressAsync("Escape");

        await Expect(page.Locator("#question-card")).ToHaveCountAsync(0);
        await Expect(page.Locator("#capture-input")).ToHaveValueAsync(text);
        await Expect(page.Locator("#put-back-note")).ToContainTextAsync("Your message is back");
        await Expect(page.Locator(".toast").Last).ToContainTextAsync("Questions cancelled — nothing was changed");
        await Expect(page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = text }).Locator("[data-stop=none]")).ToContainTextAsync("Questions cancelled");

        // The composer is a normal message box again.
        await page.Locator("#capture-input").FillAsync("");
        await app.WaitForCapturesIdleAsync();
    }
}
