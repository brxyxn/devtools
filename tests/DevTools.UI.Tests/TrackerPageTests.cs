using Bunit;
using DevTools.AI;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Tracker;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.UI.Tests;

/// <summary>The Daily Tracker page in the full shell: the Assistant panel and its composer, AI cards with Undo, keys, views.</summary>
public class TrackerPageTests : ShellTestContext
{
    private CaptureWorker? _worker;

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    // The capture worker is a hosted service; bUnit does not run the host, so tests that need AI start it.
    private void StartWorker()
    {
        _worker = Services.GetServices<IHostedService>().OfType<CaptureWorker>().Single();
        _worker.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    protected override void Dispose(bool disposing)
    {
        _worker?.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    private void GiveClaudeAKey()
    {
        Settings.Values[AiSettings.ModelKey(AiProvider.Claude)] = "claude-test";
        Secrets.Values[AiSettings.SecretKey(AiProvider.Claude)] = "test-key";
    }

    private static void Type(IRenderedComponent<MainLayout> layout, string text) =>
        layout.Find("#capture-input").Input(text);

    [Fact]
    public async Task Without_a_key_the_composer_adds_plain_tasks_and_points_to_settings()
    {
        var layout = RenderShell<TrackerPage>();

        var noKey = layout.Find("#assistant-no-key");
        Assert.Contains("The Assistant needs an AI provider", noKey.TextContent);
        Assert.Contains("Add a key", noKey.QuerySelector("button")!.TextContent);
        Assert.Contains("Add task", layout.Find("#send-capture").TextContent);
        Assert.Equal("Type a task — AI is off", layout.Find("#capture-input").GetAttribute("placeholder"));
        Assert.Contains("No AI provider", layout.Find(".model-chip").TextContent);

        Type(layout, "Review PAY-1423 refund flow");
        layout.Find("#send-capture").Click();

        layout.WaitForAssertion(() =>
        {
            var row = layout.Find("[data-item]");
            Assert.Equal("Review PAY-1423 refund flow", row.GetAttribute("data-title"));
            Assert.Contains("PAY-1423", row.QuerySelector(".chip")!.TextContent);
        });
        Assert.Equal("", layout.Find("#capture-input").GetAttribute("value") ?? "");
        Assert.Contains("The Assistant needs an AI provider", layout.Find("#assistant-body").TextContent);

        // Sent within the draft's 500 ms debounce: the pending save must not bring the sent text back.
        await Task.Delay(700, Ct);
        Assert.False(ToolState.Values.ContainsKey($"{TrackerPage.ToolId}/draft"));
    }

    [Fact]
    public void A_capture_shows_one_card_per_action_and_undo_reverts_one_item()
    {
        GiveClaudeAKey();
        Model = new ScriptedChatClientFactory(
            Calls(
                (TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Refund flow", ["ticketKey"] = "PAY-1423", ["status"] = "doing" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Alert noise", ["ticketKey"] = "OPS-88", ["status"] = "blocked", ["blockedNote"] = "creds" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = "Call Ana" })),
            Say("Added three items."));
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
        var layout = RenderShell<TrackerPage>();
        Assert.Contains("Claude · claude-test", layout.Find(".model-chip").TextContent);

        Type(layout, "started PAY-1423, OPS-88 blocked until creds, call Ana");
        layout.Find("#send-capture").Click();

        // Cards appear one by one while the model runs; the summary line comes when the capture completes.
        layout.WaitForAssertion(() => Assert.Contains("Done — 3 changes", layout.Find("#assistant-body").TextContent), TimeSpan.FromSeconds(5));
        Assert.Equal(3, layout.FindAll("#assistant-body [data-fn]").Count);
        Assert.Equal(3, layout.FindAll("[data-item]").Count);

        layout.Fire(c => c.FindAll("#assistant-body [data-act=undo]")[1], e => e.Click());

        layout.WaitForAssertion(() =>
        {
            Assert.Equal(["Refund flow", "Call Ana"], layout.FindAll("[data-item]").Select(r => r.GetAttribute("data-title")).Order(StringComparer.Ordinal).Reverse());
            Assert.Single(layout.FindAll("#assistant-body [data-act=redo]"));
        });
    }

    [Fact]
    public void A_provider_error_keeps_the_text_and_offers_save_as_plain_task()
    {
        GiveClaudeAKey();
        Model = new ScriptedChatClientFactory(Fail(new HttpRequestException("Too Many Requests", null, System.Net.HttpStatusCode.TooManyRequests)));
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
        var layout = RenderShell<TrackerPage>();

        Type(layout, "remember the dentist");
        layout.Find("#send-capture").Click();

        layout.WaitForAssertion(() => Assert.Contains("429 Too Many Requests", layout.Find("#assistant-body .callout-err").TextContent), TimeSpan.FromSeconds(5));
        Assert.Contains("Your text is kept — nothing was changed", layout.Find("#assistant-body").TextContent);
        Assert.Contains("remember the dentist", layout.Find("#assistant-body .msg-user").TextContent);
        Assert.Empty(layout.FindAll("[data-item]"));

        layout.Find("#assistant-body [data-act=save-plain]").Click();

        layout.WaitForAssertion(() => Assert.Equal("remember the dentist", layout.Find("[data-item]").GetAttribute("data-title")));
    }

    [Fact]
    public async Task Undo_last_ai_action_shortcut_undoes_the_newest_card()
    {
        GiveClaudeAKey();
        Model = new ScriptedChatClientFactory(
            Calls(
                (TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = "First" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = "Second" })),
            Say("Ok."));
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
        var layout = RenderShell<TrackerPage>();
        Type(layout, "first and second");
        layout.Find("#send-capture").Click();
        // Wait for the capture to finish, not just for both rows: the items appear while the model is still writing
        // its closing text, and actions of a running capture cannot be undone yet (CaptureService skips them).
        layout.WaitForAssertion(() => Assert.Contains("Done — 2 changes", layout.Find("#assistant-body").TextContent), TimeSpan.FromSeconds(5));
        Assert.Equal(2, layout.FindAll("[data-item]").Count);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.UndoAi));

        layout.WaitForAssertion(() => Assert.Equal(["First"], layout.FindAll("[data-item]").Select(r => r.GetAttribute("data-title"))));
    }

    [Fact]
    public async Task Clicking_the_status_cycles_and_x_marks_the_selected_item_done()
    {
        var tracker = Services.GetRequiredService<TrackerService>();
        await tracker.CreateAsync(new NewItem("Write notes"), Ct);
        var layout = RenderShell<TrackerPage>();

        layout.Find("[data-item] .st").Click();
        layout.WaitForAssertion(() => Assert.Equal("Doing", layout.Find("[data-item]").GetAttribute("data-status")));

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Next));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.MarkDone));

        layout.WaitForAssertion(() => Assert.Equal("Done", layout.Find("[data-item]").GetAttribute("data-status")));
        Assert.Contains("1 of 1 done", layout.Find("#done-count").TextContent);
    }

    [Fact]
    public async Task Pending_shows_yesterdays_open_items_with_age_and_moves_them_to_today()
    {
        var tracker = Services.GetRequiredService<TrackerService>();
        var yesterday = tracker.Today.AddDays(-1);
        await tracker.CreateAsync(new NewItem("Fix OPS-88 alert noise", Day: yesterday), Ct);
        await tracker.CreateAsync(new NewItem("Finished yesterday", Day: yesterday, Status: ItemStatus.Done), Ct);
        var layout = RenderShell<TrackerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.ShowPending));

        layout.WaitForAssertion(() => Assert.Equal(["Fix OPS-88 alert noise"], layout.FindAll("[data-view=pending] [data-item]").Select(r => r.GetAttribute("data-title"))));
        Assert.Contains("1 day", layout.Find("[data-view=pending] .age").TextContent);

        layout.Find("#move-all").Click();

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("[data-view=pending] [data-item]")));
        var moved = Assert.Single(await tracker.DayAsync(tracker.Today, Ct));
        Assert.Equal(yesterday, moved.OriginDay);
    }

    [Fact]
    public async Task Standup_is_generated_from_tracker_data_and_copied_as_markdown()
    {
        var tracker = Services.GetRequiredService<TrackerService>();
        await tracker.CreateAsync(new NewItem("Release notes", Day: TrackerDays.PreviousWorkday(tracker.Today), Status: ItemStatus.Done), Ct);
        await tracker.CreateAsync(new NewItem("Review PAY-1423", Status: ItemStatus.Doing), Ct);
        var layout = RenderShell<TrackerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.Standup));

        layout.WaitForAssertion(() => Assert.Contains("- Release notes", layout.Find("#standup-text").GetAttribute("value")));
        Assert.Contains("- Review PAY-1423", layout.Find("#standup-text").GetAttribute("value"));

        layout.Find("#copy-markdown").Click();

        Assert.Contains(TrackerJs.Invocations["copyText"], i => ((string)i.Arguments[0]!).StartsWith("### Yesterday", StringComparison.Ordinal));
    }

    [Fact]
    public void Settings_ai_section_saves_a_key_without_showing_it_again()
    {
        var layout = RenderShell<TrackerPage>();
        Shell.Open(ShellOverlay.Settings, "ai");
        layout.Render();

        layout.Find("#model-claude").Input("claude-sonnet-5-5");
        layout.Find("#model-claude").Blur();
        Assert.Equal("claude-sonnet-5-5", Settings.Values[AiSettings.ModelKey(AiProvider.Claude)]);
        layout.Find("#key-claude").Input("sk-ant-test");
        layout.Find("#key-claude").Blur();

        Assert.Equal("sk-ant-test", Secrets.Values[AiSettings.SecretKey(AiProvider.Claude)]);
        layout.WaitForAssertion(() =>
        {
            Assert.Equal("", layout.Find("#key-claude").GetAttribute("value") ?? "");
            Assert.Contains("Saved", layout.Find("#key-claude").GetAttribute("placeholder"));
            Assert.Contains("Connected", layout.Find("#set-ai [data-provider=claude]").TextContent);
        });
    }

    [Fact]
    public void Settings_eye_button_shows_the_typed_key_without_saving_it()
    {
        var layout = RenderShell<TrackerPage>();
        Shell.Open(ShellOverlay.Settings, "ai");
        layout.Render();

        layout.Find("#key-claude").Input("sk-ant-test");
        Assert.Equal("password", layout.Find("#key-claude").GetAttribute("type"));

        // The button keeps focus in the field (mousedown preventDefault), so no blur fires and nothing is saved yet.
        layout.Find("#set-ai [data-provider=claude] [data-act=toggle-key]").Click();

        Assert.Equal("text", layout.Find("#key-claude").GetAttribute("type"));
        Assert.Equal("sk-ant-test", layout.Find("#key-claude").GetAttribute("value"));
        Assert.Equal("true", layout.Find("#set-ai [data-provider=claude] [data-act=toggle-key]").GetAttribute("aria-pressed"));
        Assert.False(Secrets.Values.ContainsKey(AiSettings.SecretKey(AiProvider.Claude)));

        layout.Find("#set-ai [data-provider=claude] [data-act=toggle-key]").Click();
        Assert.Equal("password", layout.Find("#key-claude").GetAttribute("type"));
    }

    [Fact]
    public void Settings_openai_card_has_a_thinking_switch_and_claude_has_none()
    {
        var layout = RenderShell<TrackerPage>();
        Shell.Open(ShellOverlay.Settings, "ai");
        layout.Render();

        Assert.Empty(layout.FindAll("#set-ai [data-provider=claude] input[type=checkbox]"));

        layout.Find("#set-ai [data-provider=openai] .provider-head").Click();
        var toggle = layout.Find("#thinking-openai");
        Assert.True(toggle.HasAttribute("checked")); // on by default
        Assert.Contains("/v1/responses", layout.Find("#set-ai [data-provider=openai]").TextContent);

        toggle.Change(false);

        Assert.Equal(false, Settings.Values[AiSettings.ThinkingKey(AiProvider.OpenAI)]);
    }

    [Fact]
    public void Settings_local_model_needs_no_key_and_lists_the_servers_models()
    {
        // The catalog asks a fake server instead of localhost.
        Models.Json = """{"data":[{"id":"qwen3:8b"},{"id":"llama3.1:8b"}]}""";
        var layout = RenderShell<TrackerPage>();
        Shell.Open(ShellOverlay.Settings, "ai");
        layout.Render();
        layout.Find("#set-ai [data-provider=local] .provider-head").Click();

        var card = () => layout.Find("#set-ai [data-provider=local]");
        Assert.Contains("API key (optional)", card().TextContent);
        Assert.True(card().QuerySelector("[data-act=test]")!.HasAttribute("disabled"));

        layout.Find("#set-ai [data-provider=local] [data-preset=Ollama]").Click();
        Assert.Equal("http://127.0.0.1:11434/v1", Settings.Values[AiSettings.EndpointKey(AiProvider.Local)]);

        layout.Find("#set-ai [data-provider=local] [data-act=refresh-models]").Click();

        layout.WaitForAssertion(() =>
        {
            // The first model is picked when none was set, so the card is ready without any key.
            Assert.Equal("llama3.1:8b", Settings.Values[AiSettings.ModelKey(AiProvider.Local)]);
            layout.Find("#model-local").Focus();
            Assert.Equal(["llama3.1:8b", "qwen3:8b"], card().QuerySelectorAll("[role=option] .label").Select(o => o.TextContent));
            Assert.Contains("127.0.0.1:11434 · llama3.1:8b", card().TextContent);
            Assert.Contains("Connected", card().TextContent);
            Assert.False(card().QuerySelector("[data-act=test]")!.HasAttribute("disabled"));
        });
        Assert.False(Secrets.Values.ContainsKey(AiSettings.SecretKey(AiProvider.Local)));

        // Thinking is on by default; the switch turns it off.
        Assert.True(layout.Find("#thinking-local").HasAttribute("checked"));
        layout.Find("#thinking-local").Change(false);
        Assert.Equal(false, Settings.Values[AiSettings.ThinkingKey(AiProvider.Local)]);
    }

    [Fact]
    public void Settings_model_field_only_lists_the_models_the_provider_reports()
    {
        Models.Json = """{"data":[{"id":"claude-opus-5-5"},{"id":"claude-haiku-5-5"}]}""";
        var layout = RenderShell<TrackerPage>();
        Shell.Open(ShellOverlay.Settings, "ai");
        layout.Render();

        // No key yet: nothing to ask, so no list and no built-in guesses.
        layout.Find("#model-claude").Focus();
        Assert.Empty(layout.FindAll("#set-ai [data-provider=claude] [role=option]"));
        Assert.Empty(layout.FindAll("#set-ai [data-provider=claude] .combo-toggle"));
        Assert.Empty(Models.Requests);

        // Saving a key reads the list with it.
        layout.Find("#key-claude").Input("sk-ant-test");
        layout.Find("#key-claude").Blur();
        layout.WaitForAssertion(() => Assert.Single(Models.Requests));
        layout.Find("#model-claude").Focus();
        Assert.Equal(["claude-opus-5-5", "claude-haiku-5-5"],
            layout.FindAll("#set-ai [data-provider=claude] [role=option] .label").Select(o => o.TextContent));

        // Azure can't list its deployments with a key: a plain field, no Refresh models.
        layout.Find("#set-ai [data-provider=azurefoundry] .provider-head").Click();
        var azure = layout.Find("#set-ai [data-provider=azurefoundry]");
        Assert.Null(azure.QuerySelector(".combo-toggle"));
        Assert.Null(azure.QuerySelector("[data-act=refresh-models]"));
        Assert.Equal("Your deployment name", layout.Find("#model-azurefoundry").GetAttribute("placeholder"));
    }

    [Fact]
    public async Task Item_editor_selects_keep_enter_and_escape_while_open()
    {
        var tracker = Services.GetRequiredService<TrackerService>();
        var item = (await tracker.CreateAsync(new NewItem("Write notes"), Ct)).After;
        var layout = RenderShell<TrackerPage>();
        layout.Find("[data-item]").DoubleClick();

        // An open list takes Esc and Enter for itself: the editor stays open.
        var priority = () => layout.Find("#edit-priority");
        priority().KeyDown("ArrowDown");
        priority().KeyDown("Escape");
        priority().KeyDown("ArrowDown");
        priority().KeyDown("ArrowDown");
        priority().KeyDown("Enter");
        Assert.NotNull(layout.Find(".item-edit"));
        Assert.Equal("P1", priority().TextContent.Trim());

        // Enter on the closed select still saves the edit, as with a native <select>.
        priority().KeyDown("Enter");
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".item-edit")));
        Assert.Equal(1, (await tracker.GetAsync(item.Id, Ct))!.Priority);
    }

    [Fact]
    public async Task The_composer_sits_at_the_bottom_of_the_assistant_panel_and_nothing_is_above_the_views_but_the_tabs()
    {
        GiveClaudeAKey();
        var layout = RenderShell<TrackerPage>();

        var panel = layout.Find("aside.tr-rail");
        Assert.Equal("Assistant", panel.GetAttribute("aria-label"));
        Assert.NotNull(panel.QuerySelector(".composer-wrap #capture-input"));
        Assert.Equal("composer-wrap", panel.Children.Last().ClassName);
        Assert.Empty(layout.FindAll(".capture-wrap"));
        Assert.Empty(layout.FindAll("#add-manually"));
        // The page is: tabs, then the views + panel grid (no capture bar in between), then the floating button and status bar.
        Assert.Equal(["tabs", "tr", "fab", "statusbar"], layout.Find(".tr-page").Children.Select(c => c.ClassList.First(n => n is "tabs" or "tr" or "fab" or "statusbar")));
        Assert.Equal("Log what you did, plan, or ask…", layout.Find("#capture-input").GetAttribute("placeholder"));
        Assert.Equal("Hold to talk (Alt+M)", layout.Find("#mic").GetAttribute("data-tip"));
        Assert.Contains("Send", layout.Find("#send-capture").TextContent);

        // Every tab keeps the panel and its composer.
        foreach (var tab in new[] { TrackerTool.ShowPending, TrackerTool.ShowHistory, TrackerTool.Standup })
        {
            await layout.InvokeAsync(() => layout.Instance.OnShortcut(tab));
            layout.WaitForAssertion(() => Assert.NotNull(layout.Find("aside.tr-rail #capture-input")));
        }
    }

    [Fact]
    public void An_empty_day_with_a_key_invites_the_first_message_without_remembers_today()
    {
        GiveClaudeAKey();
        var layout = RenderShell<TrackerPage>();

        var empty = layout.Find("#assistant-empty");
        Assert.Contains("Tell the Assistant what you’re doing", empty.TextContent);
        Assert.Equal(2, empty.QuerySelectorAll(".chip").Length);
        Assert.Empty(layout.FindAll("#assistant-no-key"));
        Assert.Empty(layout.FindAll("#remembers-today"));
    }

    // ---- v1.11.0: stop a reply -------------------------------------------------------------------------------

    // A model that holds its answer at the gate: the reply stays "running" until the test stops it.
    private Gate HoldingModel(Func<Turn[]>? before = null)
    {
        GiveClaudeAKey();
        var gate = new Gate();
        Model = new ScriptedChatClientFactory(_ => [.. before?.Invoke() ?? [], Hold(gate, "Moving OPS-88 to")]);
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
        return gate;
    }

    [Fact]
    public async Task Send_turns_into_stop_while_a_reply_runs_and_a_stop_with_nothing_applied_shows_no_card()
    {
        var gate = HoldingModel();
        var layout = RenderShell<TrackerPage>();
        Assert.Empty(layout.FindAll("#stop-capture"));

        Type(layout, "start the ADR, move OPS-88 to tomorow");
        layout.Find("#send-capture").Click();
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        layout.WaitForAssertion(() =>
        {
            Assert.Empty(layout.FindAll("#send-capture"));
            Assert.Contains("Stop", layout.Find("#stop-capture").TextContent);
            Assert.Contains("Claude is working…", layout.Find(".capture-foot .hint").TextContent);
            Assert.True(layout.Find("#assistant").HasAttribute("data-running"));
        });

        layout.Find("#stop-capture").Click();

        // The text comes back once the stop has finished (the Send button may return a moment earlier).
        layout.WaitForAssertion(() => Assert.Equal("start the ADR, move OPS-88 to tomorow", layout.Find("#capture-input").GetAttribute("value")), TimeSpan.FromSeconds(5));
        Assert.Contains("Your message is back — fix it and send again.", layout.Find("#put-back-note").TextContent);
        Assert.NotNull(layout.Find("#send-capture"));
        Assert.Empty(layout.FindAll("#stop-capture"));
        Assert.False(layout.Find("#assistant").HasAttribute("data-running"));
        Assert.Contains("Stopped", layout.Find("[data-stop=none]").TextContent);
        Assert.Empty(layout.FindAll(".stop-card"));
        Assert.Contains("Moving OPS-88 to", layout.Find("#assistant-body .ai-text").TextContent); // streamed text stays
        Assert.Empty(layout.FindAll("#assistant-body .typing"));
    }

    [Fact]
    public async Task The_stop_card_appears_only_when_something_was_applied_and_roll_back_undoes_it()
    {
        Item? adr = null; // services must be registered before the first one is resolved, so the item comes second
        var gate = HoldingModel(() => [Call(TrackerFunctions.SetStatus, new() { ["id"] = adr!.Id.ToString(), ["status"] = "doing" })]);
        adr = (await Services.GetRequiredService<TrackerService>().CreateAsync(new NewItem("Write ADR"), Ct)).After;
        var layout = RenderShell<TrackerPage>();

        Type(layout, "start the ADR");
        layout.Find("#send-capture").Click();
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("#assistant-body [data-fn]")));
        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.StopReply)); // Esc / palette

        layout.WaitForAssertion(() => Assert.Contains("You stopped this reply · 1 change was already made", layout.Find(".stop-card[data-stop=open]").TextContent), TimeSpan.FromSeconds(5));
        Assert.Equal("Doing", layout.Find("[data-item]").GetAttribute("data-status")); // kept until the user decides
        Assert.Contains("Roll back 1 change", layout.Find(".stop-card [data-act=roll-back]").TextContent);
        Assert.Contains("btn-primary", layout.Find(".stop-card [data-act=roll-back]").ClassName);

        layout.Find(".stop-card [data-act=roll-back]").Click();

        layout.WaitForAssertion(() =>
        {
            Assert.Contains("Rolled back — nothing from this message is left", layout.Find(".stop-card[data-stop=rolled-back]").TextContent);
            Assert.Equal("Todo", layout.Find("[data-item]").GetAttribute("data-status"));
            Assert.Single(layout.FindAll("#assistant-body [data-act=redo]"));
        });
    }

    [Fact]
    public async Task A_draft_typed_while_the_reply_ran_is_kept_and_the_stopped_text_is_not_put_back()
    {
        var gate = HoldingModel();
        var layout = RenderShell<TrackerPage>();
        Type(layout, "the message sent by mistake");
        layout.Find("#send-capture").Click();
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("#stop-capture")));

        // The box stays editable while the reply runs, but sending waits.
        Type(layout, "the next message");
        layout.Find("#stop-capture").Click();

        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("[data-stop=none]")), TimeSpan.FromSeconds(5));
        await Task.Delay(200, Ct); // give a (wrong) put-back the time to happen
        Assert.Equal("the next message", layout.Find("#capture-input").GetAttribute("value"));
        Assert.Empty(layout.FindAll("#put-back-note"));
    }

    [Fact]
    public async Task A_draft_save_still_writing_when_the_message_is_sent_does_not_bring_the_sent_text_back()
    {
        // The draft is saved 500 ms after the last keystroke. Pause a little longer, then press Enter: that save is
        // already writing, and on a slow disk (CI wrote single rows in up to 1.4 s) it can land after the send has
        // deleted the draft. The sent text must not come back as the draft; it did in the v1.15.1 release run, in the
        // E2E test that opened the Tracker after another test's message was sent.
        var draftKey = $"{TrackerPage.ToolId}/draft";
        var draftWriting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowDisk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ToolState.BeforeSet = key =>
        {
            if (key != draftKey)
            {
                return Task.CompletedTask;
            }

            draftWriting.TrySetResult();
            return slowDisk.Task;
        };
        var layout = RenderShell<TrackerPage>();

        Type(layout, "Review PAY-1423 refund flow");
        await draftWriting.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        layout.Find("#send-capture").Click();
        layout.WaitForAssertion(() => Assert.Equal("Review PAY-1423 refund flow", layout.Find("[data-item]").GetAttribute("data-title")));
        slowDisk.SetResult();

        layout.WaitForAssertion(() => Assert.Equal("", layout.Find("#capture-input").GetAttribute("value") ?? ""), TimeSpan.FromSeconds(5));
        await Task.Delay(200, Ct); // give the held write the time to land
        Assert.False(await layout.InvokeAsync(() => ToolState.Values.ContainsKey(draftKey)));
    }

    [Fact]
    public void A_conversation_shows_a_day_divider_the_users_bubble_and_remembers_today()
    {
        GiveClaudeAKey();
        Model = new ScriptedChatClientFactory(Say("Noted."));
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
        var layout = RenderShell<TrackerPage>();

        Type(layout, "first message");
        layout.Find("#send-capture").Click();

        layout.WaitForAssertion(() => Assert.Contains("Noted.", layout.Find("#assistant-body").TextContent), TimeSpan.FromSeconds(5));
        var body = layout.Find("#assistant-body");
        Assert.Equal("day-div", body.Children[0].ClassName);
        Assert.Equal("Wed 2 Dec", body.Children[0].TextContent);
        Assert.Contains("is-user", layout.Find("#assistant-body .msg-meta").ClassName);
        Assert.Equal("first message", layout.Find("#assistant-body .msg-user").TextContent);
        Assert.Empty(layout.FindAll("#assistant-empty"));
        Assert.Equal(
            "The AI sees today's messages, so you can refer to them (“that ticket”, “the review”). Tomorrow starts a fresh conversation.",
            layout.Find("#remembers-today").GetAttribute("data-tip"));
    }

    [Fact]
    public async Task Mod_j_and_slash_open_the_drawer_when_narrow_and_the_close_button_hides_it()
    {
        TrackerJs.Setup<bool>("isNarrow").SetResult(true);
        var layout = RenderShell<TrackerPage>();
        Assert.DoesNotContain("is-open", layout.Find("aside.tr-rail").ClassName);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.ToggleAssistant));
        layout.WaitForAssertion(() => Assert.Contains("is-open", layout.Find("aside.tr-rail").ClassName));
        Assert.Equal("true", layout.Find("#assistant-fab").GetAttribute("aria-expanded"));
        Assert.NotEmpty(TrackerJs.Invocations["focusComposer"]);

        layout.Find("aside.tr-rail .close-drawer").Click();
        Assert.DoesNotContain("is-open", layout.Find("aside.tr-rail").ClassName);

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.FocusCapture));
        layout.WaitForAssertion(() => Assert.Contains("is-open", layout.Find("aside.tr-rail").ClassName));

        // The floating button toggles it too.
        layout.Find("#assistant-fab").Click();
        Assert.DoesNotContain("is-open", layout.Find("aside.tr-rail").ClassName);
    }

    [Fact]
    public async Task Mod_j_only_focuses_the_composer_when_the_panel_is_always_visible()
    {
        var layout = RenderShell<TrackerPage>();

        await layout.InvokeAsync(() => layout.Instance.OnShortcut(TrackerTool.ToggleAssistant));

        Assert.DoesNotContain("is-open", layout.Find("aside.tr-rail").ClassName);
        Assert.Single(TrackerJs.Invocations["focusComposer"]);
    }

    // ---- v1.12.0: follow-up questions -------------------------------------------------------------------------

    private static Turn Ask(params (string Question, string[] Options)[] questions) =>
        Call(TrackerFunctions.AskUser, new()
        {
            ["questions"] = System.Text.Json.JsonSerializer.SerializeToElement(questions.Select(q => new
            {
                question = q.Question,
                options = q.Options.Select(o => new { label = o, detail = o == "PAY" ? "Payments" : null }),
            })),
        });

    // A model that asks, then (after the answers) creates the ticket.
    private void AskingModel(params (string Question, string[] Options)[] questions)
    {
        GiveClaudeAKey();
        Model = new ScriptedChatClientFactory(
            Ask(questions),
            Call(TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Payment retries bug", ["ticketKey"] = "PAY-1500", ["status"] = "doing" }),
            Say("Created PAY-1500 and started it."));
        Services.AddSingleton<IChatClientFactory>(Model);
        StartWorker();
    }

    private static readonly (string, string[]) _project = ("Which project should the ticket go in?", ["PAY", "PLAT", "No ticket key — a plain task"]);
    private static readonly (string, string[]) _priority = ("What priority?", ["P1", "P2", "P3", "No priority"]);

    // The element a FocusAsync call targeted (bUnit marks @ref elements with blazor:elementreference).
    private string? LastFocused() =>
        JSInterop.Invocations.LastOrDefault(i => i.Identifier == "Blazor._internal.domWrapper.focus").Arguments is [Microsoft.AspNetCore.Components.ElementReference e, ..] ? e.Id : null;

    private static string? RefOf(AngleSharp.Dom.IElement element) => element.GetAttribute("blazor:elementreference");

    private IRenderedComponent<MainLayout> SendAndWaitForQuestion(string text = "add a ticket for the payment retries bug and start it")
    {
        var layout = RenderShell<TrackerPage>();
        Type(layout, text);
        layout.Find("#send-capture").Click();
        layout.WaitForAssertion(() => Assert.NotNull(layout.Find("#question-card")), TimeSpan.FromSeconds(5));
        return layout;
    }

    [Fact]
    public void Two_questions_are_asked_one_at_a_time_and_the_answers_continue_the_capture()
    {
        AskingModel(_project, _priority);
        var layout = SendAndWaitForQuestion();

        var body = layout.Find("#assistant-body");
        Assert.Contains("I have 2 quick questions before I change anything.", body.TextContent);
        Assert.Single(layout.FindAll("#question-card"));
        Assert.Contains("Question 1 of 2", layout.Find("#question-card .ask-head").TextContent);
        Assert.Equal(["on", ""], layout.FindAll(".ask-dots i").Select(i => i.GetAttribute("class") ?? ""));
        Assert.Equal("Which project should the ticket go in?", layout.Find(".ask-q").TextContent);
        Assert.Equal(3, layout.FindAll(".opt").Count);
        Assert.Contains("Payments", layout.Find(".opt .d").TextContent);
        Assert.True(layout.Find("#assistant").HasAttribute("data-waiting"));
        Assert.Contains("Answering question 1 of 2", layout.Find("#answer-note").TextContent);
        Assert.Equal("Type your own answer…", layout.Find("#capture-input").GetAttribute("placeholder"));
        Assert.Contains("cancel", layout.Find("#cancel-questions").TextContent);
        Assert.NotNull(layout.Find("#assistant-fab .badge-dot"));
        Assert.True(layout.Find("#send-capture").HasAttribute("disabled")); // an empty answer can't be sent
        Assert.Empty(layout.FindAll("[data-item]"));

        // An option click: a small bubble names its question, the second card follows.
        layout.Fire(c => c.FindAll(".opt")[0], e => e.Click());
        layout.WaitForAssertion(() => Assert.Contains("Question 2 of 2", layout.Find("#question-card .ask-head").TextContent));
        var answer = layout.Find("[data-answer='0']");
        Assert.Contains("1 of 2 · Which project should the ticket go in?", answer.QuerySelector(".q-ref")!.TextContent);
        Assert.EndsWith("PAY", answer.TextContent);
        Assert.Contains("Answering question 2 of 2", layout.Find("#answer-note").TextContent);
        Assert.Single(layout.FindAll("#question-card"));

        // A typed answer works the same way; then the capture continues and creates the ticket.
        Type(layout, "P1, it's urgent");
        layout.Find("#send-capture").Click();

        layout.WaitForAssertion(() => Assert.Equal("Payment retries bug", layout.Find("[data-item]").GetAttribute("data-title")), TimeSpan.FromSeconds(5));
        layout.WaitForAssertion(() => Assert.Contains("Created PAY-1500 and started it.", layout.Find("#assistant-body").TextContent), TimeSpan.FromSeconds(5));
        Assert.Contains("2 of 2 · What priority?", layout.Find("[data-answer='1'] .q-ref").TextContent);
        Assert.EndsWith("P1, it's urgent", layout.Find("[data-answer='1']").TextContent);
        Assert.Empty(layout.FindAll("#question-card"));
        Assert.Empty(layout.FindAll("#answer-note"));
        Assert.False(layout.Find("#assistant").HasAttribute("data-waiting"));
        Assert.Equal("", layout.Find("#capture-input").GetAttribute("value") ?? "");
    }

    [Fact]
    public void A_single_question_has_no_counter_and_skip_answers_it()
    {
        AskingModel(_project);
        var layout = SendAndWaitForQuestion();

        Assert.DoesNotContain("quick questions", layout.Find("#assistant-body").TextContent);
        Assert.Empty(layout.FindAll("#question-card .ask-head"));
        Assert.Contains("Answering the question", layout.Find("#answer-note").TextContent);

        layout.Find("#skip-question").Click();

        layout.WaitForAssertion(() => Assert.Contains("Created PAY-1500", layout.Find("#assistant-body").TextContent), TimeSpan.FromSeconds(5));
        Assert.EndsWith("Skipped", layout.Find("[data-answer='0']").TextContent); // the model reads FollowUps.SkippedText
        Assert.DoesNotContain("of 1", layout.Find("[data-answer='0'] .q-ref").TextContent);
    }

    [Fact]
    public async Task Arrow_keys_move_between_the_composer_and_the_options()
    {
        AskingModel(_project);
        var layout = SendAndWaitForQuestion();
        var options = layout.FindAll(".opt");

        // ↑ from a non-empty composer moves the caret, not the focus.
        Type(layout, "PA");
        await layout.Find("#capture-input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Null(LastFocused());

        // ↑ from the empty composer lands on the last option; ↑ again moves up; ↑ at the top stays.
        Type(layout, "");
        await layout.Find("#capture-input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal(RefOf(options[2]), LastFocused());
        await layout.FireAsync(c => c.FindAll(".opt")[2], e => e.KeyDownAsync(new KeyboardEventArgs { Key = "ArrowUp" }));
        Assert.Equal(RefOf(options[1]), LastFocused());
        await layout.FireAsync(c => c.FindAll(".opt")[0], e => e.KeyDownAsync(new KeyboardEventArgs { Key = "ArrowUp" }));
        Assert.Equal(RefOf(options[0]), LastFocused());

        // ↓ moves down; ↓ from the last option goes back to the composer.
        await layout.FireAsync(c => c.FindAll(".opt")[0], e => e.KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
        Assert.Equal(RefOf(options[1]), LastFocused());
        var composerFocusBefore = TrackerJs.Invocations.Count(i => i.Identifier == "focusComposer");
        await layout.FireAsync(c => c.FindAll(".opt")[2], e => e.KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
        Assert.Equal(composerFocusBefore + 1, TrackerJs.Invocations.Count(i => i.Identifier == "focusComposer"));

        // Enter on a focused button is the browser's own click: it picks the option.
        layout.Fire(c => c.FindAll(".opt")[1], e => e.Click());
        layout.WaitForAssertion(() => Assert.EndsWith("PLAT", layout.Find("[data-answer='0']").TextContent), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Esc_cancels_the_questions_and_puts_the_text_back()
    {
        AskingModel(_project, _priority);
        var layout = SendAndWaitForQuestion();
        layout.Fire(c => c.FindAll(".opt")[0], e => e.Click());
        layout.WaitForAssertion(() => Assert.Contains("Question 2 of 2", layout.Find("#question-card").TextContent));
        Type(layout, "half an answ");

        // tracker.js sends Esc here while #assistant[data-waiting] is set; the hint button does the same.
        layout.Find("#cancel-questions").Click();

        layout.WaitForAssertion(() => Assert.Equal("add a ticket for the payment retries bug and start it", layout.Find("#capture-input").GetAttribute("value")), TimeSpan.FromSeconds(5));
        Assert.Empty(layout.FindAll("#question-card"));
        Assert.Contains("Questions cancelled", layout.Find("[data-stop=none]").TextContent);
        Assert.Contains("Your message is back", layout.Find("#put-back-note").TextContent);
        Assert.False(layout.Find("#assistant").HasAttribute("data-waiting"));
        Assert.Contains("Questions cancelled — nothing was changed", layout.Find(".toast").TextContent);
        Assert.Empty(layout.FindAll("[data-item]"));
        Assert.Single(Model!.Configs); // never continued
    }
}
