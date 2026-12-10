using DevTools.AI;
using DevTools.Core.Tracker;
using Microsoft.AspNetCore.Http.HttpResults;

namespace DevTools.Web.Api;

/// <summary>
/// Daily Tracker REST API: <c>/api/items</c> and <c>/api/captures</c>, all listed in the OpenAPI document
/// (<c>/openapi/v1.json</c>). Items are soft-deleted one at a time; there is deliberately no collection DELETE
/// (the earlier project's API deleted every row when the body was missing).
/// </summary>
// DEV NOTE: minimal APIs map a route to a lambda; parameters are bound by name and type (route values, query string,
// JSON body, DI services) — like an Echo/chi handler that gets its inputs already parsed. TypedResults
// (`Results<Ok<T>, NotFound>`) make the possible responses part of the signature, so the OpenAPI document lists them.
public static class TrackerEndpoints
{
    public static IEndpointRouteBuilder MapTrackerApi(this IEndpointRouteBuilder app)
    {
        var items = app.MapGroup("/api/items").WithTags("Items");

        items.MapGet("/", ListItemsAsync)
            .WithSummary("List items")
            .WithDescription("Items on a day (default today). status = open, done or all (default all).");
        items.MapGet("/{id:guid}", GetItemAsync).WithSummary("Get one item");
        items.MapPost("/", CreateItemAsync).WithSummary("Create an item");
        items.MapPatch("/{id:guid}", PatchItemAsync).WithSummary("Change fields of an item");
        items.MapDelete("/{id:guid}", DeleteItemAsync).WithSummary("Soft-delete one item (no collection delete exists)");

        var captures = app.MapGroup("/api/captures").WithTags("Captures");
        captures.MapPost("/", PostCaptureAsync)
            .WithSummary("Send text to the tracker")
            .WithDescription("With an AI provider the text is turned into actions; without one it becomes a plain task. Waits until done.");
        captures.MapGet("/", ListCapturesAsync).WithSummary("Captures of a day (default today)");
        captures.MapGet("/{id:guid}", GetCaptureAsync).WithSummary("Get one capture, with its follow-up questions and answers");
        captures.MapPost("/{id:guid}/actions/{index:int}/undo", UndoActionAsync).WithSummary("Undo one applied action");
        // v1.11.0: stop a reply, then answer "roll back what it already changed?".
        captures.MapPost("/{id:guid}/stop", StopCaptureAsync)
            .WithSummary("Stop a queued or running capture")
            .WithDescription("Actions already applied stay applied until rollback or keep. 409 (with the capture) when it is not running.");
        captures.MapPost("/{id:guid}/rollback", RollBackCaptureAsync)
            .WithSummary("Roll back what a stopped capture changed")
            .WithDescription("Undoes its applied actions, newest first. 409 when the capture is not stopped or the question was already answered.");
        captures.MapPost("/{id:guid}/keep", KeepCaptureAsync)
            .WithSummary("Keep what a stopped capture changed")
            .WithDescription("Closes the stop question; each action keeps its undo. 409 when the capture is not stopped or the question was already answered.");
        // v1.12.0: answer the follow-up questions of a waiting capture.
        captures.MapPost("/{id:guid}/answers", AnswerCaptureAsync)
            .WithSummary("Answer a capture's follow-up questions")
            .WithDescription("One answer per open question: an option (0-based), a text, or skipped. 202 and the capture continues; 409 when it is not waiting; 400 when the count or an option is wrong. POST /stop cancels the questions instead.");
        return app;
    }

    private static async Task<Ok<IReadOnlyList<ItemDto>>> ListItemsAsync(TrackerService tracker, DateOnly? day, string? status, CancellationToken ct)
    {
        var items = await tracker.DayAsync(day ?? tracker.Today, ct);
        IEnumerable<Item> filtered = status?.ToLowerInvariant() switch
        {
            "open" => items.Where(i => i.Status != ItemStatus.Done),
            "done" => items.Where(i => i.Status == ItemStatus.Done),
            _ => items,
        };
        return TypedResults.Ok<IReadOnlyList<ItemDto>>([.. filtered.Select(ItemDto.From)]);
    }

    private static async Task<Results<Ok<ItemDto>, NotFound>> GetItemAsync(Guid id, TrackerService tracker, CancellationToken ct) =>
        await tracker.GetAsync(id, ct) is { DeletedUtc: null } item ? TypedResults.Ok(ItemDto.From(item)) : TypedResults.NotFound();

    private static async Task<Results<Created<ItemDto>, ValidationProblem>> CreateItemAsync(CreateItemRequest body, TrackerService tracker, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Title))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["A title is required."] });
        }

        var change = await tracker.CreateAsync(new NewItem(
            body.Title,
            body.Kind ?? ItemKind.Task,
            body.Details,
            body.Status ?? ItemStatus.Todo,
            body.Priority,
            body.Day,
            body.DueUtc,
            body.TicketKey,
            body.TicketUrl,
            body.Tags,
            body.BlockedNote), ct);
        return TypedResults.Created($"/api/items/{change.After.Id}", ItemDto.From(change.After));
    }

    private static async Task<Results<Ok<ItemDto>, NotFound>> PatchItemAsync(Guid id, PatchItemRequest body, TrackerService tracker, CancellationToken ct)
    {
        try
        {
            if (body.Day is { } day)
            {
                await tracker.MoveAsync(id, day, ct);
            }

            var change = await tracker.UpdateAsync(id, new ItemPatch(
                body.Title, body.Kind, body.Details, body.Status, body.BlockedNote, body.Priority, body.DueUtc, false, body.TicketKey, body.TicketUrl, body.Tags), ct);
            return TypedResults.Ok(ItemDto.From(change.After));
        }
        catch (UnknownItemException)
        {
            return TypedResults.NotFound();
        }
    }

    private static async Task<Results<NoContent, NotFound>> DeleteItemAsync(Guid id, TrackerService tracker, CancellationToken ct)
    {
        try
        {
            await tracker.DeleteAsync(id, ct);
            return TypedResults.NoContent();
        }
        catch (UnknownItemException)
        {
            return TypedResults.NotFound();
        }
    }

    private static async Task<Results<Ok<CaptureDto>, ValidationProblem>> PostCaptureAsync(CaptureRequest body, CaptureService captures, CancellationToken ct)
    {
        try
        {
            var capture = await captures.SubmitAndWaitAsync(body.Text ?? "", CaptureSource.Typed, ct);
            return TypedResults.Ok(CaptureDto.From(capture));
        }
        catch (ArgumentException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ex.Message] });
        }
    }

    private static async Task<Ok<IReadOnlyList<CaptureDto>>> ListCapturesAsync(CaptureService captures, TrackerService tracker, DateOnly? day, CancellationToken ct) =>
        TypedResults.Ok<IReadOnlyList<CaptureDto>>([.. (await captures.CapturesAsync(day ?? tracker.Today, ct)).Select(CaptureDto.From)]);

    private static async Task<Results<Ok<CaptureDto>, NotFound>> GetCaptureAsync(Guid id, ITrackerStore store, CancellationToken ct) =>
        await store.GetCaptureAsync(id, ct) is { } capture ? TypedResults.Ok(CaptureDto.From(capture)) : TypedResults.NotFound();

    private static async Task<Results<Accepted<CaptureDto>, NotFound, Conflict<CaptureDto>, ValidationProblem>> AnswerCaptureAsync(
        Guid id, AnswersRequest body, CaptureService captures, CancellationToken ct)
    {
        var answers = (body.Answers ?? []).Select(a => new FollowUpAnswer(a.Option, a.Text, a.Skipped ?? false)).ToList();
        var result = await captures.AnswerAsync(id, answers, ct);
        return result.Outcome switch
        {
            CaptureOutcome.Ok => TypedResults.Accepted($"/api/captures/{id}", CaptureDto.From(result.Capture!)),
            CaptureOutcome.Conflict => TypedResults.Conflict(CaptureDto.From(result.Capture!)),
            CaptureOutcome.Invalid => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["answers"] = [result.Error ?? "Invalid answers."] }),
            _ => TypedResults.NotFound(),
        };
    }

    private static async Task<Results<Ok<CaptureDto>, NotFound>> UndoActionAsync(Guid id, int index, CaptureService captures, CancellationToken ct) =>
        await captures.UndoAsync(id, index, ct) is { } capture ? TypedResults.Ok(CaptureDto.From(capture)) : TypedResults.NotFound();

    private static async Task<Results<Ok<CaptureDto>, NotFound, Conflict<CaptureDto>>> StopCaptureAsync(Guid id, CaptureService captures, CancellationToken ct) =>
        ToHttp(await captures.StopAsync(id, ct));

    private static async Task<Results<Ok<CaptureDto>, NotFound, Conflict<CaptureDto>>> RollBackCaptureAsync(Guid id, CaptureService captures, CancellationToken ct) =>
        ToHttp(await captures.RollBackStoppedAsync(id, ct));

    private static async Task<Results<Ok<CaptureDto>, NotFound, Conflict<CaptureDto>>> KeepCaptureAsync(Guid id, CaptureService captures, CancellationToken ct) =>
        ToHttp(await captures.KeepStoppedAsync(id, ct));

    // DEV NOTE: a switch expression over the outcome, like a Go `switch r.Outcome { case … }` that returns the
    // status. Each arm converts implicitly to the Results<…> union.
    private static Results<Ok<CaptureDto>, NotFound, Conflict<CaptureDto>> ToHttp(CaptureResult result) => result.Outcome switch
    {
        CaptureOutcome.Ok => TypedResults.Ok(CaptureDto.From(result.Capture!)),
        CaptureOutcome.Conflict => TypedResults.Conflict(CaptureDto.From(result.Capture!)),
        _ => TypedResults.NotFound(),
    };
}

// DEV NOTE: request/response types ("DTOs") are separate from the domain classes so the API's JSON shape does not
// change when a column is added. System.Text.Json writes enums as strings here because of the converter registered in
// DevToolsHost (JsonStringEnumConverter).

public sealed record ItemDto(
    Guid Id, ItemKind Kind, string Title, string? Details, ItemStatus Status, string? BlockedNote, int? Priority,
    DateOnly Day, DateOnly OriginDay, DateTime? DueUtc, string? TicketKey, string? TicketUrl, IReadOnlyList<string> Tags,
    int SortOrder, DateTime CreatedUtc, DateTime UpdatedUtc, DateTime? DoneUtc)
{
    public static ItemDto From(Item i) => new(
        i.Id, i.Kind, i.Title, i.Details, i.Status, i.BlockedNote, i.Priority, i.Day, i.OriginDay, i.DueUtc, i.TicketKey, i.TicketUrl,
        i.Tags, i.SortOrder, i.CreatedUtc, i.UpdatedUtc, i.DoneUtc);
}

public sealed record CreateItemRequest(
    string Title, ItemKind? Kind = null, string? Details = null, ItemStatus? Status = null, int? Priority = null, DateOnly? Day = null,
    DateTime? DueUtc = null, string? TicketKey = null, string? TicketUrl = null, IReadOnlyList<string>? Tags = null, string? BlockedNote = null);

/// <summary>Only the fields present change. <c>Day</c> carries the item to that day and keeps its age.</summary>
public sealed record PatchItemRequest(
    string? Title = null, ItemKind? Kind = null, string? Details = null, ItemStatus? Status = null, string? BlockedNote = null, int? Priority = null,
    DateOnly? Day = null, DateTime? DueUtc = null, string? TicketKey = null, string? TicketUrl = null, IReadOnlyList<string>? Tags = null);

public sealed record CaptureRequest(string? Text);

/// <summary>v1.12.0: one answer per open question, in order.</summary>
public sealed record AnswersRequest(IReadOnlyList<AnswerRequest>? Answers);

/// <summary>An option (0-based), a typed answer, or skipped.</summary>
public sealed record AnswerRequest(int? Option = null, string? Text = null, bool? Skipped = null);

public sealed record ActionDto(int Index, string FunctionName, Guid? ItemId, ActionState State, bool Undone, string? Detail, ItemDto? Before, ItemDto? After);

public sealed record CaptureDto(
    Guid Id, DateOnly Day, CaptureSource Source, string Text, string? Provider, string? Model, DateTime CreatedUtc, CaptureState State,
    string? ResponseText, string? ErrorText, StopResolution? StopResolution, IReadOnlyList<ActionDto> Actions,
    IReadOnlyList<IReadOnlyList<FollowUpQuestion>> Questions, IReadOnlyList<IReadOnlyList<FollowUpAnswer>> Answers)
{
    // v1.12.0: Questions and Answers hold one list per ask_user round; the newest round is open while State is Waiting.
    public static CaptureDto From(CaptureMessage c) => From(c, FollowUps.Rounds(c));

    private static CaptureDto From(CaptureMessage c, IReadOnlyList<FollowUpRound> rounds) => new(
        c.Id, c.Day, c.Source, c.Text, c.Provider, c.Model, c.CreatedUtc, c.State, c.ResponseText, c.ErrorText, c.StopResolution,
        [.. c.Actions.Select(a => new ActionDto(
            a.Index, a.FunctionName, a.ItemId, a.State, a.UndoneUtc is not null, a.Detail,
            ItemSnapshots.Read(a.BeforeJson) is { } before ? ItemDto.From(before) : null,
            ItemSnapshots.Read(a.AfterJson) is { } after ? ItemDto.From(after) : null))],
        [.. rounds.Select(r => r.Questions)],
        [.. rounds.Where(r => r.Answers is not null).Select(r => r.Answers!)]);
}
