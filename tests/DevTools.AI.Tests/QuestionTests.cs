using System.Text.Json;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using Microsoft.Extensions.AI;
using static DevTools.Tests.Shared.ScriptedChatClient;

namespace DevTools.AI.Tests;

/// <summary>
/// v1.12.0: follow-up questions. The fake model calls <c>ask_user</c>; the capture waits; the answers continue the
/// same capture with the questions and answers as the call's result.
/// </summary>
public class QuestionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // As a provider client hands it over: a JsonElement.
    private static Turn Ask(params (string Question, string[] Options)[] questions) =>
        Call(TrackerFunctions.AskUser, new()
        {
            ["questions"] = JsonSerializer.SerializeToElement(questions.Select(q => new
            {
                question = q.Question,
                options = q.Options.Select(o => new { label = o }),
            })),
        });

    private static readonly (string, string[]) _project = ("Which project should the ticket go in?", ["PAY", "PLAT", "No ticket key — a plain task"]);
    private static readonly (string, string[]) _priority = ("What priority?", ["P1", "P2", "P3"]);

    private static Turn CreateTicket(string key, int priority) =>
        Call(TrackerFunctions.CreateItem, new() { ["kind"] = "ticket", ["title"] = "Payment retries bug", ["ticketKey"] = key, ["priority"] = priority, ["status"] = "doing" });

    // The ask_user result the model received in the request (the tool message's last result).
    private static string? AskResult(IList<ChatMessage> request) =>
        request.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .LastOrDefault(r => request.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(c => c.CallId == r.CallId && c.Name == TrackerFunctions.AskUser))
            ?.Result?.ToString();

    [Fact]
    public async Task Ask_user_ends_the_turn_and_saves_the_questions()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project, _priority), Say("I would have guessed.")));

        var capture = await h.CaptureAsync("add a ticket for the payment retries bug and start it");

        Assert.Equal(CaptureState.Waiting, capture.State);
        Assert.Null(capture.ResponseText);
        Assert.Empty(capture.Actions);
        Assert.Empty(await h.TodayAsync()); // nothing changed before the answers
        Assert.Single(h.Model.Last!.Requests); // the model got no further round after ask_user

        var round = Assert.Single(FollowUps.Rounds((await h.Store.GetCaptureAsync(capture.Id, Ct))!));
        Assert.False(round.IsAnswered);
        Assert.Equal(["Which project should the ticket go in?", "What priority?"], round.Questions.Select(q => q.Question));
        Assert.Equal(["PAY", "PLAT", "No ticket key — a plain task"], round.Questions[0].Options.Select(o => o.Label));
        Assert.Contains("\"v\":1", (await h.Store.GetCaptureAsync(capture.Id, Ct))!.QuestionsJson);
        Assert.False(h.Captures.IsRunning(capture.Id));
    }

    [Fact]
    public async Task Answers_continue_the_same_capture_with_the_questions_and_answers_as_the_tool_result()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project, _priority), CreateTicket("PAY-1500", 1), Say("Created PAY-1500 and started it.")));
        var waiting = await h.CaptureAsync("add a ticket for the payment retries bug and start it");

        var result = await h.Captures.AnswerAsync(waiting.Id, [new(Option: 0), new(Text: "P1, it's urgent")], Ct);
        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        Assert.Equal(CaptureState.Running, result.Capture!.State);
        var done = await WaitDoneAsync(h, waiting.Id);

        Assert.Equal(CaptureState.Completed, done.State);
        Assert.Equal(waiting.Id, done.Id);
        Assert.Equal("Created PAY-1500 and started it.", done.ResponseText);
        var item = Assert.Single(await h.TodayAsync());
        Assert.Equal(("PAY-1500", ItemStatus.Doing), (item.TicketKey, item.Status));

        // The continuation's first request: [system, user, assistant(ask_user call), tool(result)] — the model picks
        // up right after its call, and the result names each question and its answer.
        var continuation = h.Model.Last!.Requests[0];
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool], continuation.Select(m => m.Role));
        var call = Assert.Single(continuation[2].Contents.OfType<FunctionCallContent>());
        Assert.Equal(TrackerFunctions.AskUser, call.Name);
        Assert.Contains("Which project", call.Arguments!["questions"]!.ToString());
        var answer = AskResult(continuation)!;
        Assert.Contains("Which project should the ticket go in? → PAY", answer);
        Assert.Contains("What priority? → P1, it's urgent (typed)", answer);

        var saved = Assert.Single(FollowUps.Rounds(done));
        Assert.True(saved.IsAnswered);
    }

    [Fact]
    public async Task A_skipped_question_tells_the_model_to_use_its_judgement()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project), Say("Ok.")));
        var waiting = await h.CaptureAsync("add a ticket for the payment retries bug");

        await h.Captures.AnswerAsync(waiting.Id, [FollowUpAnswer.Skip], Ct);
        await WaitDoneAsync(h, waiting.Id);

        Assert.Contains("→ " + FollowUps.SkippedText, AskResult(h.Model.Last!.Requests[0]));
    }

    [Fact]
    public async Task The_third_round_of_questions_is_refused()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project), Ask(_priority), Ask(_project), Say("Acting on what I have.")));
        var capture = await h.CaptureAsync("add a ticket");

        await h.Captures.AnswerAsync(capture.Id, [new(Option: 0)], Ct);
        Assert.Equal(CaptureState.Waiting, (await WaitDoneAsync(h, capture.Id)).State); // a second round is allowed
        await h.Captures.AnswerAsync(capture.Id, [new(Option: 1)], Ct);
        var done = await WaitDoneAsync(h, capture.Id);

        Assert.Equal(CaptureState.Completed, done.State);
        Assert.Equal("Acting on what I have.", done.ResponseText);
        Assert.Equal(2, FollowUps.Rounds(done).Count);
        var refusal = h.Model.Last!.Requests[^1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last();
        Assert.Equal(TrackerFunctions.NoMoreQuestions, refusal.Result?.ToString());
    }

    [Theory]
    [InlineData("""[{"question":"Which project?","options":[{"label":"PAY"}]}]""", "2 to 4 options")]
    [InlineData("""[{"question":"Which project?","options":["A","B","C","D","E"]}]""", "2 to 4 options")]
    [InlineData("""[]""", "Ask 1 to 3 questions")]
    [InlineData("""[{"q":"a","options":["A","B"]},{"question":"b","options":["A","B"]},{"question":"c","options":["A","B"]},{"question":"d","options":["A","B"]}]""", "Ask 1 to 3 questions")]
    [InlineData("""[{"options":["A","B"]}]""", "no 'question' text")]
    [InlineData("""[{"question":"Which?","options":["A","BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"]}]""", "at most 80 characters")]
    [InlineData("\"not json\"", "must be an array")]
    public async Task Invalid_ask_user_arguments_come_back_to_the_model_as_an_error(string questions, string error)
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.AskUser, new() { ["questions"] = JsonDocument.Parse(questions).RootElement }),
            Say("I'll act without asking.")));

        var capture = await h.CaptureAsync("add a ticket");

        Assert.Equal(CaptureState.Completed, capture.State);
        Assert.Equal("I'll act without asking.", capture.ResponseText);
        Assert.Null(capture.QuestionsJson);
        var result = h.Model.Last!.Requests[^1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result?.ToString();
        Assert.StartsWith("Error: ", result);
        Assert.Contains(error, result);
    }

    [Fact]
    public async Task Lenient_arguments_are_accepted_plain_string_options_and_plain_objects()
    {
        // Small models send options as strings; the scripted client hands over .NET objects, not JsonElements.
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(
            Call(TrackerFunctions.AskUser, new()
            {
                ["questions"] = new List<Dictionary<string, object?>>
                {
                    new() { ["question"] = "Which one?", ["options"] = new[] { "Fix login bug", "Fix login test" } },
                },
            })));

        var capture = await h.CaptureAsync("close the login one");

        Assert.Equal(CaptureState.Waiting, capture.State);
        Assert.Equal(["Fix login bug", "Fix login test"], Assert.Single(Assert.Single(FollowUps.Rounds(capture)).Questions).Options.Select(o => o.Label));
    }

    [Fact]
    public async Task Cancelling_the_questions_stops_the_capture_with_nothing_changed()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project, _priority)));
        var waiting = await h.CaptureAsync("add a ticket for the payment retries bug and start it");

        var result = await h.Captures.StopAsync(waiting.Id, Ct);

        Assert.Equal(CaptureOutcome.Ok, result.Outcome);
        Assert.Equal(CaptureState.Stopped, result.Capture!.State);
        Assert.Null(result.Capture.StopResolution);
        Assert.NotNull(FollowUps.Open(result.Capture)); // unanswered: the panel says "Questions cancelled"
        Assert.Empty(await h.TodayAsync());
        Assert.Single(h.Model.Configs); // never continued
        Assert.Equal(CaptureState.Stopped, (await h.Store.GetCaptureAsync(waiting.Id, Ct))!.State);

        // Cancelled once; answering or cancelling again is a conflict.
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.StopAsync(waiting.Id, Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.AnswerAsync(waiting.Id, [new(Option: 0), new(Option: 0)], Ct)).Outcome);
    }

    [Fact]
    public async Task Cancelling_after_an_action_offers_the_roll_back_question()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory());
        var adr = await h.AddAsync("Write ADR");
        h.Model.Script = _ =>
        [
            Calls(
                (TrackerFunctions.SetStatus, new() { ["id"] = adr.Id.ToString(), ["status"] = "doing" }),
                (TrackerFunctions.AskUser, new() { ["questions"] = JsonSerializer.SerializeToElement(new[] { new { question = "Which ticket?", options = new[] { "PAY-1", "PAY-2" } } }) })),
        ];
        var waiting = await h.CaptureAsync("start the ADR and close the ticket");
        Assert.Equal(CaptureState.Waiting, waiting.State);
        Assert.Equal(1, Assert.Single(FollowUps.Rounds(waiting)).ActionsBefore);

        var stopped = (await h.Captures.StopAsync(waiting.Id, Ct)).Capture!;

        Assert.Equal(CaptureState.Stopped, stopped.State);
        Assert.Null(stopped.StopResolution); // the v1.11.0 roll back / keep card applies
        Assert.Equal(CaptureOutcome.Ok, (await h.Captures.RollBackStoppedAsync(waiting.Id, Ct)).Outcome);
        Assert.Equal(ItemStatus.Todo, Assert.Single(await h.TodayAsync()).Status);
    }

    [Fact]
    public async Task Answers_are_checked_against_the_questions()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Ask(_project, _priority)));
        var waiting = await h.CaptureAsync("add a ticket");

        Assert.Equal(CaptureOutcome.NotFound, (await h.Captures.AnswerAsync(Guid.NewGuid(), [new(Option: 0)], Ct)).Outcome);
        var tooFew = await h.Captures.AnswerAsync(waiting.Id, [new(Option: 0)], Ct);
        Assert.Equal(CaptureOutcome.Invalid, tooFew.Outcome);
        Assert.Contains("Expected 2 answers", tooFew.Error);
        Assert.Equal(CaptureOutcome.Invalid, (await h.Captures.AnswerAsync(waiting.Id, [new(Option: 3), new(Option: 0)], Ct)).Outcome);
        Assert.Equal(CaptureOutcome.Invalid, (await h.Captures.AnswerAsync(waiting.Id, [new(Text: "  "), new(Option: 0)], Ct)).Outcome);
        Assert.Equal(CaptureState.Waiting, (await h.Store.GetCaptureAsync(waiting.Id, Ct))!.State);

        h.Model.Script = _ => [Say("Ok.")];
        var done = await h.CaptureAsync("something else");
        Assert.Equal(CaptureOutcome.Conflict, (await h.Captures.AnswerAsync(done.Id, [FollowUpAnswer.Skip], Ct)).Outcome);
    }

    [Fact]
    public async Task A_plan_request_is_never_offered_ask_user()
    {
        await using var h = new TrackerHarness(new ScriptedChatClientFactory(Say("Start with the review.")));

        await h.CaptureAsync("", CaptureSource.Plan);

        var functions = new TrackerFunctions(new CaptureMessage(), h.Tracker, () => { });
        Assert.DoesNotContain(TrackerFunctions.AskUser, functions.Tools(readOnly: true).Select(t => t.Name));
        Assert.Contains(TrackerFunctions.AskUser, functions.Tools().Select(t => t.Name));
        Assert.DoesNotContain("ask_user", TrackerFunctions.SystemPrompt([], h.Clock, CaptureSource.Plan));
        Assert.Contains("ask_user", TrackerFunctions.SystemPrompt([], h.Clock, CaptureSource.Typed));
    }

    // The job ends when the capture completes, waits again, stops or fails; the store then holds the final state.
    private static async Task<CaptureMessage> WaitDoneAsync(TrackerHarness h, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!h.Captures.IsRunning(id) && await h.Store.GetCaptureAsync(id, Ct) is { State: not CaptureState.Running } capture)
            {
                return capture;
            }

            await Task.Delay(20, Ct);
        }

        throw new TimeoutException("The capture did not finish.");
    }
}
