using DevTools.AI;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static DevTools.Tests.Shared.ScriptedChatClient;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// v1.11.0: a message sent with a typo is stopped with Esc while the reply runs, the change it already made is rolled
/// back, and the text comes back to be fixed and sent again. The fake model holds its answer at a gate, like a slow
/// provider that is still writing.
/// </summary>
[Collection(AppCollection.Name)]
public class TrackerStopTests(AppFixture app)
{
    [Fact]
    public async Task Esc_stops_the_reply_roll_back_undoes_it_and_the_fixed_text_is_resent()
    {
        const string title = "Write ADR stop-e2e";
        const string typo = "start the ADR stop-e2e, move OPS-88 to tomorow";
        const string fixedText = "start the ADR stop-e2e, move OPS-88 to tomorrow";
        var item = (await app.Services.GetRequiredService<TrackerService>().CreateAsync(new NewItem(title), TestContext.Current.CancellationToken)).After;
        var gate = new Gate();
        app.Model.Script = messages => messages.Last(m => m.Role == ChatRole.User).Text == typo
            ? [Call(TrackerFunctions.SetStatus, new() { ["id"] = item.Id.ToString(), ["status"] = "doing" }), Hold(gate, "Moving OPS-88 to")]
            : [Say("Started the ADR and moved OPS-88.")];

        var page = await app.NewPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        var row = page.Locator($"[data-view=today] [data-item][data-title='{title}']");
        // Its own message by text: the panel shows the whole day, shared with the other E2E tests.
        var message = page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = typo });

        await page.Locator("#capture-input").FillAsync(typo);
        await page.Keyboard.PressAsync("Enter");

        // Running: one change applied, the answer still streaming, Send turned into Stop.
        await Expect(message.Locator("[data-fn=set_status]")).ToHaveCountAsync(1);
        await Expect(message.Locator(".ai-text")).ToContainTextAsync("Moving OPS-88 to");
        await Expect(page.Locator("#stop-capture")).ToBeVisibleAsync();
        await Expect(row).ToHaveAttributeAsync("data-status", "Doing");

        // Esc in the composer stops it.
        await page.Locator("#capture-input").FocusAsync();
        await page.Keyboard.PressAsync("Escape");

        var card = message.Locator(".stop-card");
        await Expect(card).ToContainTextAsync("You stopped this reply · 1 change was already made");
        await Expect(page.Locator("#send-capture")).ToBeVisibleAsync();
        Assert.True(gate.Cancelled, "the provider call was cancelled");
        // The text is back, ready to fix.
        await Expect(page.Locator("#capture-input")).ToHaveValueAsync(typo);
        await Expect(page.Locator("#put-back-note")).ToContainTextAsync("Your message is back");

        await card.Locator("[data-act=roll-back]").ClickAsync();
        await Expect(card).ToContainTextAsync("Rolled back — nothing from this message is left");
        await Expect(row).ToHaveAttributeAsync("data-status", "Todo");
        await Expect(message.Locator("[data-act=redo]")).ToHaveCountAsync(1);

        // Fix the typo and send again.
        await page.Locator("#capture-input").FillAsync(fixedText);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = fixedText })).ToContainTextAsync("Started the ADR and moved OPS-88.");
        await Expect(page.Locator("#put-back-note")).ToHaveCountAsync(0);

        // After a reload the stopped message shows its answer, and the question is not asked again.
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        var stopped = page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = typo });
        await Expect(stopped.Locator(".stop-card")).ToContainTextAsync("Rolled back");
        await Expect(stopped.Locator("[data-act=roll-back]")).ToHaveCountAsync(0);
        await app.WaitForCapturesIdleAsync();
    }

    [Fact]
    public async Task Esc_during_a_recording_cancels_the_recording_not_the_reply()
    {
        var gate = new Gate();
        app.Model.Script = _ => [Hold(gate, "Still thinking")];
        // Chromium's fake microphone, granted without a prompt, so hold-to-talk records in a headless browser.
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        var channel = Environment.GetEnvironmentVariable("DEVTOOLS_E2E_CHANNEL");
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Channel = string.IsNullOrEmpty(channel) ? null : channel,
            Args = ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"],
        });
        var context = await browser.NewContextAsync(new() { BaseURL = app.BaseUrl, ViewportSize = new() { Width = 1400, Height = 900 }, Permissions = ["microphone"] });
        // Watches the composer from the first paint, for the failure message below.
        await context.AddInitScriptAsync(RecordingWatcher);
        var page = await context.NewPageAsync();
        var opened = DateTime.UtcNow;
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);

        const string text = "a slow question for the recording test";
        await page.Locator("#capture-input").FillAsync(text);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#stop-capture")).ToBeVisibleAsync();

        try
        {
            // Hold Alt+M: recording starts; Esc while still holding cancels it.
            await page.Keyboard.DownAsync("Alt");
            await page.Keyboard.DownAsync("m");
            await Expect(page.Locator("[data-mode=recording]")).ToBeVisibleAsync();
            await page.Keyboard.PressAsync("Escape");
            await page.Keyboard.UpAsync("m");
            await page.Keyboard.UpAsync("Alt");

            await Expect(page.Locator("[data-mode=text]")).ToBeVisibleAsync();
            await Expect(page.Locator("#stop-capture")).ToBeVisibleAsync(); // the reply still runs
            Assert.False(gate.Cancelled, "the Esc that cancelled the recording also stopped the reply");
        }
        catch (Exception ex)
        {
            // Failed on CI's Linux runners (v1.15.1, run 48613051209) and never locally: the recording never showed
            // for 15 s, yet the server had started it (it read voice.microphone and began the Whisper download). Say
            // what the page and the server saw, so the next failure explains itself.
            var report = await DescribeRecordingAsync(page, opened);
            // The reply is still held at the gate. Let it finish: captures run one at a time, so otherwise every later
            // tracker test waits behind it (the three after this one failed with 0 cards).
            gate.Open();
            await app.WaitForCapturesIdleAsync();
            Assert.Fail($"{ex.Message}\n\n{report}");
        }

        // The next Esc stops it.
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#assistant-body .capture-msg").Filter(new() { HasText = text }).Locator("[data-stop=none]")).ToBeVisibleAsync();
        await app.WaitForCapturesIdleAsync();

        // The stopped text is put back in the composer and saved as its draft (v1.11.0): clear it for the next test.
        await app.CloseAndClearTrackerDraftAsync(page, text);
    }

    /// <summary>
    /// Records, in <c>window.__recordingLog</c>, each change of the composer's mode and every toast or error callout
    /// that appears. Toasts are gone after 5 s and a mode can flip back between two polls of Expect, so the state left
    /// at the timeout is not enough. Timestamps are performance.now(), the same clock as tracker.js's trace.
    /// </summary>
    // DEV NOTE: a raw string literal ("""...""") keeps the JS readable without escaping quotes, like a JS template
    // literal or a Go backquoted string. AddInitScriptAsync runs it in every new page before the page's own scripts.
    private const string RecordingWatcher = """
        (() => {
          const log = window.__recordingLog = [];
          const add = (what) => { log.push(`${Math.round(performance.now())} ${what}`); if (log.length > 60) log.shift(); };
          const shown = new WeakSet();
          let mode = null;
          new MutationObserver(() => {
            const now = [...document.querySelectorAll('[data-mode]')].map(e => e.dataset.mode).join(',') || '(none)';
            if (now !== mode) { mode = now; add(`mode ${now}`); }
            for (const el of document.querySelectorAll('.toast, .capture-callout')) {
              if (!shown.has(el)) { shown.add(el); add(`shown: ${el.innerText.trim()}`); }
            }
          }).observe(document, { subtree: true, childList: true, attributes: true, attributeFilter: ['data-mode'] });
        })();
        """;

    /// <summary>What the page (tracker.js state and trace, the watcher's log) and the server (shortcut and recording steps) saw.</summary>
    private async Task<string> DescribeRecordingAsync(IPage page, DateTime since)
    {
        string browser;
        try
        {
            // The same URL TrackerInterop imports, so this is the page's own module instance and its live state.
            browser = await page.EvaluateAsync<string>("""
                async () => {
                  const tracker = await import(new URL('_content/devtools-ui/js/tracker.js', document.baseURI).href);
                  return JSON.stringify({
                    tracker: tracker.debugState(),
                    watcher: window.__recordingLog ?? '(no watcher)',
                    modes: [...document.querySelectorAll('[data-mode]')].map(e => e.dataset.mode),
                    voiceError: document.querySelector('.capture-callout')?.innerText ?? null,
                    toasts: document.querySelector('.toasts')?.innerText ?? null,
                    focus: document.activeElement?.id || document.activeElement?.tagName,
                  }, null, 1);
                }
                """);
        }
        catch (PlaywrightException e)
        {
            browser = $"(could not read the page: {e.Message})";
        }

        var server = app.ServerLog.Since(since).Where(l => l.Contains("CaptureBar", StringComparison.Ordinal) || l.Contains("MainLayout", StringComparison.Ordinal) || l.Contains("Voice", StringComparison.Ordinal));
        return $"""
            Recording diagnostics
            Browser: {browser}
            Server (shortcuts and recording steps since the page opened):
              {string.Join("\n  ", server.TakeLast(60))}
            """;
    }
}
