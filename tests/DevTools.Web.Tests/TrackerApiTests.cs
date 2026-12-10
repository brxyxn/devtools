using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevTools.AI;
using DevTools.AI.Voice;
using DevTools.Core.Settings;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using DevTools.Web.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.Web.Tests;

/// <summary>The REST API (/api/items, /api/captures) on the tracker's real services, in memory.</summary>
public class TrackerApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The same JSON options as the app: enums as text.
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task Items_can_be_created_listed_patched_and_soft_deleted()
    {
        await using var app = await StartAsync();
        var client = app.GetTestClient();

        var created = await client.PostAsJsonAsync("/api/items", new { title = "Review PAY-1423 refund flow", priority = 1 }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<ItemDto>(_json, Ct))!;
        Assert.Equal("PAY-1423", item.TicketKey);
        Assert.Equal(ItemKind.Ticket, item.Kind);
        Assert.Equal($"/api/items/{item.Id}", created.Headers.Location!.ToString());

        var listed = await client.GetFromJsonAsync<List<ItemDto>>("/api/items", _json, Ct);
        Assert.Equal([item.Id], listed!.Select(i => i.Id));

        var patched = await client.PatchAsJsonAsync($"/api/items/{item.Id}", new { status = "Done" }, Ct);
        Assert.Equal(ItemStatus.Done, (await patched.Content.ReadFromJsonAsync<ItemDto>(_json, Ct))!.Status);
        Assert.Contains("\"status\":\"Done\"", await (await client.GetAsync($"/api/items/{item.Id}", Ct)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/items/{item.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/items/{item.Id}", Ct)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<ItemDto>>("/api/items", _json, Ct))!);
    }

    [Fact]
    public async Task There_is_no_way_to_delete_every_item()
    {
        await using var app = await StartAsync();

        var response = await app.GetTestClient().DeleteAsync("/api/items", Ct);

        Assert.True(response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, response.StatusCode.ToString());
    }

    [Fact]
    public async Task Invalid_input_gets_a_validation_problem_and_unknown_ids_404()
    {
        await using var app = await StartAsync();
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/items", new { title = "  " }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/captures", new { text = "" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"/api/items/{Guid.NewGuid()}", new { title = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/captures/{Guid.NewGuid()}/actions/0/undo", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_capture_waits_for_the_model_and_its_actions_can_be_undone()
    {
        var model = new ScriptedChatClientFactory(
            Calls(
                (TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Refund flow", ["ticketKey"] = "PAY-1423" }),
                (TrackerFunctions.CreateItem, new() { ["kind"] = "task", ["title"] = "Call Ana" })),
            Say("Added two items."));
        await using var app = await StartAsync(model, withKey: true);
        var client = app.GetTestClient();

        var response = await client.PostAsJsonAsync("/api/captures", new { text = "started PAY-1423, call Ana" }, Ct);
        var capture = (await response.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!;

        Assert.Equal(CaptureState.Completed, capture.State);
        Assert.Equal("Claude", capture.Provider);
        Assert.Equal(2, capture.Actions.Count);
        Assert.Equal("Refund flow", capture.Actions[0].After!.Title);

        var undone = await client.PostAsync($"/api/captures/{capture.Id}/actions/0/undo", null, Ct);
        Assert.True((await undone.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!.Actions[0].Undone);
        Assert.Equal(["Call Ana"], (await client.GetFromJsonAsync<List<ItemDto>>("/api/items", _json, Ct))!.Select(i => i.Title));
        Assert.Single((await client.GetFromJsonAsync<List<CaptureDto>>("/api/captures", _json, Ct))!);
    }

    [Fact]
    public async Task Without_a_key_a_capture_is_a_plain_task()
    {
        await using var app = await StartAsync();

        var response = await app.GetTestClient().PostAsJsonAsync("/api/captures", new { text = "write the report" }, Ct);
        var capture = (await response.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!;

        Assert.Null(capture.Provider);
        Assert.Equal(TrackerFunctions.CreateItem, Assert.Single(capture.Actions).FunctionName);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_tracker_api()
    {
        await using var app = await StartAsync();

        var document = await app.GetTestClient().GetStringAsync("/openapi/v1.json", Ct);

        Assert.Contains("\"/api/items\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/items/{id}\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures/{id}/actions/{index}/undo\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures/{id}/stop\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures/{id}/rollback\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures/{id}/keep\"", document, StringComparison.Ordinal);
        Assert.Contains("\"/api/captures/{id}/answers\"", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Follow_up_questions_are_shown_and_answered_over_rest()
    {
        // v1.12.0: the model asks two questions; the answers continue the same capture.
        var model = new ScriptedChatClientFactory(
            Call(TrackerFunctions.AskUser, new()
            {
                ["questions"] = JsonSerializer.SerializeToElement(new[]
                {
                    new { question = "Which project?", options = new[] { "PAY", "PLAT" } },
                    new { question = "What priority?", options = new[] { "P1", "P2", "P3" } },
                }),
            }),
            Call(TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Payment retries bug", ["ticketKey"] = "PAY-1500" }),
            Say("Created PAY-1500."));
        await using var app = await StartAsync(model, withKey: true);
        var client = app.GetTestClient();

        // POST /api/captures returns once the capture waits for the user.
        var waiting = (await (await client.PostAsJsonAsync("/api/captures", new { text = "add a ticket for the payment retries bug" }, Ct)).Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!;
        Assert.Equal(CaptureState.Waiting, waiting.State);
        var shown = (await client.GetFromJsonAsync<CaptureDto>($"/api/captures/{waiting.Id}", _json, Ct))!;
        Assert.Equal(["Which project?", "What priority?"], Assert.Single(shown.Questions).Select(q => q.Question));
        Assert.Empty(shown.Answers);

        // 400: the count or an option index is wrong.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/captures/{waiting.Id}/answers", new { answers = new object[] { new { option = 0 } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/captures/{waiting.Id}/answers", new { answers = new object[] { new { option = 5 }, new { skipped = true } } }, Ct)).StatusCode);

        var answered = await client.PostAsJsonAsync($"/api/captures/{waiting.Id}/answers", new { answers = new object[] { new { option = 0 }, new { text = "P1" } } }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, answered.StatusCode);

        // 409 once it is no longer waiting.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/captures/{waiting.Id}/answers", new { answers = new object[] { new { skipped = true }, new { skipped = true } } }, Ct)).StatusCode);
        CaptureDto? done = null;
        for (var i = 0; i < 100 && done?.State is not CaptureState.Completed; i++)
        {
            await Task.Delay(50, Ct);
            done = await client.GetFromJsonAsync<CaptureDto>($"/api/captures/{waiting.Id}", _json, Ct);
        }

        Assert.Equal(CaptureState.Completed, done!.State);
        Assert.Equal("P1", Assert.Single(done.Answers)[1].Text);
        Assert.Equal("PAY-1500", Assert.Single(await client.GetFromJsonAsync<List<ItemDto>>("/api/items", _json, Ct) ?? []).TicketKey);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/captures/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Stop_cancels_waiting_questions()
    {
        var model = new ScriptedChatClientFactory(Call(TrackerFunctions.AskUser, new() { ["questions"] = JsonSerializer.SerializeToElement(new[] { new { question = "Which?", options = new[] { "A", "B" } } }) }));
        await using var app = await StartAsync(model, withKey: true);
        var client = app.GetTestClient();
        var waiting = (await (await client.PostAsJsonAsync("/api/captures", new { text = "close it" }, Ct)).Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!;

        var stop = await client.PostAsync($"/api/captures/{waiting.Id}/stop", null, Ct);

        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        Assert.Equal(CaptureState.Stopped, (await stop.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!.State);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/captures/{waiting.Id}/answers", new { answers = new object[] { new { option = 0 } } }, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_running_capture_can_be_stopped_and_rolled_back_once()
    {
        // v1.11.0: the model applies one change, then hangs while "writing" its answer.
        var gate = new Gate();
        var model = new ScriptedChatClientFactory();
        await using var app = await StartAsync(model, withKey: true);
        var client = app.GetTestClient();
        var item = (await (await client.PostAsJsonAsync("/api/items", new { title = "Write ADR" }, Ct)).Content.ReadFromJsonAsync<ItemDto>(_json, Ct))!;
        model.Script = _ => [Call(TrackerFunctions.SetStatus, new() { ["id"] = item.Id.ToString(), ["status"] = "doing" }), Hold(gate, "Moving")];

        // POST /api/captures waits for the end, so it runs in the background while the test stops it.
        var post = client.PostAsJsonAsync("/api/captures", new { text = "start the ADR" }, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var id = (await client.GetFromJsonAsync<List<CaptureDto>>("/api/captures", _json, Ct))!.Single().Id;

        var stop = await client.PostAsync($"/api/captures/{id}/stop", null, Ct);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        var stopped = (await stop.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!;
        Assert.Equal(CaptureState.Stopped, stopped.State);
        Assert.Null(stopped.StopResolution);
        Assert.Equal(CaptureState.Stopped, (await (await post).Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!.State);

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/captures/{id}/stop", null, Ct)).StatusCode);

        var rolledBack = await client.PostAsync($"/api/captures/{id}/rollback", null, Ct);
        Assert.Equal(HttpStatusCode.OK, rolledBack.StatusCode);
        Assert.Equal(StopResolution.RolledBack, (await rolledBack.Content.ReadFromJsonAsync<CaptureDto>(_json, Ct))!.StopResolution);
        Assert.Equal(ItemStatus.Todo, (await client.GetFromJsonAsync<ItemDto>($"/api/items/{item.Id}", _json, Ct))!.Status);

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/captures/{id}/rollback", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/captures/{id}/keep", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/captures/{Guid.NewGuid()}/stop", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/captures/{Guid.NewGuid()}/keep", null, Ct)).StatusCode);
    }

    // The tracker services as the host registers them, on in-memory stores and a scripted model.
    private static async Task<WebApplication> StartAsync(ScriptedChatClientFactory? model = null, bool withKey = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var settings = new MemorySettingsStore();
        var secrets = new MemorySecretStore();
        if (withKey)
        {
            settings.Values[AiSettings.ModelKey(AiProvider.Claude)] = "claude-test";
            secrets.Values[AiSettings.SecretKey(AiProvider.Claude)] = "test-key";
        }

        builder.Services.AddSingleton<ISettingsStore>(settings);
        builder.Services.AddSingleton<ISecretStore>(secrets);
        builder.Services.AddSingleton<ITrackerStore>(new InMemoryTrackerStore());
        builder.Services.AddSingleton<IChatClientFactory>(model ?? new ScriptedChatClientFactory());
        builder.Services.AddDevToolsTracker(new VoiceOptions(Path.Combine(Path.GetTempPath(), "devtools-web-tests-whisper")));
        builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddOpenApi();

        var app = builder.Build();
        app.MapOpenApi();
        app.MapTrackerApi();
        await app.StartAsync(Ct);
        return app;
    }
}
