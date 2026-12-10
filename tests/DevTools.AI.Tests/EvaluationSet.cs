using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace DevTools.AI.Tests;

/// <summary>
/// ~20 captures with the actions a good model should produce, scored against a REAL provider. Skipped unless
/// DEVTOOLS_EVAL_PROVIDER (claude | openai | azurefoundry | local), DEVTOOLS_EVAL_MODEL and DEVTOOLS_EVAL_KEY are set
/// (plus DEVTOOLS_EVAL_ENDPOINT for Azure and local; the key is optional for local), so CI never calls a model or
/// needs a key. DEVTOOLS_EVAL_THINKING=off turns thinking off (local, or OpenAI on Chat Completions instead of Responses). Run it with:
/// <c>dotnet test --project tests/DevTools.AI.Tests -- --filter-trait "Category=Evaluation"</c>.
/// </summary>
// DEV NOTE: Microsoft.Extensions.AI.Evaluation scores a model's answer with IEvaluators that return named metrics.
// The library ships LLM-as-judge evaluators (Quality package); the check here is deterministic: did the model call
// the expected functions with the expected key fields? Comparable to a table-driven Go test with a scoring step.
[Trait("Category", "Evaluation")]
public class EvaluationSet
{
    /// <summary>
    /// One capture: the text, items that already exist, and the changes we expect. <c>Earlier</c> holds earlier
    /// messages of the same day (v1.10.0 two-turn cases, v1.11.0 several turns): they are sent first, in order, and
    /// only the last capture is scored. v1.12.0: <c>Asks</c> — the message is ambiguous, so the model must call
    /// <c>ask_user</c> before it changes anything (every other case must act without asking).
    /// </summary>
    public sealed record Case(string Text, string[] Existing, Expect[] Expected, string[]? Earlier = null, bool Asks = false);

    /// <summary>An expected applied action: the function, plus fields of the resulting item that must match.</summary>
    public sealed record Expect(string Function, string? Title = null, string? Key = null, ItemStatus? Status = null, bool HasDue = false, int? Priority = null, int? Estimate = null);

    public static TheoryData<string> CaseNames => [.. _cases.Keys];

    private static readonly Dictionary<string, Case> _cases = new()
    {
        ["start ticket"] = new("started PAY-1423", [], [new(TrackerFunctions.CreateItem, Key: "PAY-1423", Status: ItemStatus.Doing)]),
        ["start existing"] = new("started PAY-1423", ["Review PAY-1423 refund flow"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Doing)]),
        ["finish existing"] = new("finished the refund review", ["Review PAY-1423 refund flow"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Done)]),
        ["blocked with reason"] = new("OPS-88 blocked until infra rotates creds", ["Fix OPS-88 alert noise"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Blocked)]),
        ["three things"] = new("started PAY-1423, OPS-88 blocked until infra rotates creds, call Ana at 2pm", [],
            [new(TrackerFunctions.CreateItem, Key: "PAY-1423", Status: ItemStatus.Doing), new(TrackerFunctions.CreateItem, Key: "OPS-88", Status: ItemStatus.Blocked), new(TrackerFunctions.CreateItem, HasDue: true)]),
        ["due time"] = new("call the bank at 4pm", [], [new(TrackerFunctions.CreateItem, HasDue: true)]),
        ["note"] = new("note: the staging DB password rotates monthly", [], [new(TrackerFunctions.CreateItem)]),
        ["plain task"] = new("write the quarterly report", [], [new(TrackerFunctions.CreateItem)]),
        ["link ticket"] = new("the report task is tracked in DOC-12", ["Write the quarterly report"], [new(TrackerFunctions.LinkTicket, Key: "DOC-12")]),
        ["tomorrow"] = new("move the report to tomorrow", ["Write the quarterly report"], [new(TrackerFunctions.Reschedule)]),
        ["priority"] = new("the alert noise fix is top priority", ["Fix OPS-88 alert noise"], [new(TrackerFunctions.UpdateItem)]),
        ["rename"] = new("rename the report task to 'Q4 report'", ["Write the quarterly report"], [new(TrackerFunctions.UpdateItem, Title: "Q4 report")]),
        ["delete asks"] = new("delete the lunch reminder", ["Lunch reminder"], [new(TrackerFunctions.DeleteItem)]),
        ["question only"] = new("what is still open?", ["Write the quarterly report"], []),
        ["two tickets done"] = new("finished PAY-1423 and OPS-88", ["Review PAY-1423 refund flow", "Fix OPS-88 alert noise"],
            [new(TrackerFunctions.SetStatus, Status: ItemStatus.Done), new(TrackerFunctions.SetStatus, Status: ItemStatus.Done)]),
        ["spoken key"] = new("started pay fourteen twenty three", ["Review PAY-1423 refund flow"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Doing)]),
        ["spanish"] = new("empecé PAY-1423", ["Review PAY-1423 refund flow"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Doing)]),
        ["no duplicate"] = new("working on OPS-88 now", ["Fix OPS-88 alert noise"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Doing)]),
        ["unblocked"] = new("infra rotated the creds, OPS-88 is unblocked and I'm on it", ["Fix OPS-88 alert noise"], [new(TrackerFunctions.SetStatus, Status: ItemStatus.Doing)]),
        // v1.15.0: an estimate in passing ("about 30 min") becomes estimateMinutes.
        ["estimate"] = new("add a task to review Ana's PR, about 30 min", [], [new(TrackerFunctions.CreateItem, Estimate: 30)]),
        ["ticket with url"] = new("new ticket PAY-1500 https://jira.example.com/browse/PAY-1500 for chargebacks", [], [new(TrackerFunctions.CreateItem, Key: "PAY-1500")]),
        // Two turns: "it" only makes sense with today's conversation, and the second turn must change the item from
        // the first one, not create another.
        ["follow-up priority"] = new("make it P1", [], [new(TrackerFunctions.UpdateItem, Priority: 1)], Earlier: ["add a task to review Ana's PR"]),
        ["follow-up block"] = new("actually block it, waiting on infra", ["Fix PAY-1 checkout bug"], [new(TrackerFunctions.SetStatus, Key: "PAY-1", Status: ItemStatus.Blocked)], Earlier: ["start PAY-1"]),
        // v1.11.0: with earlier actions sent back as text, small local models (qwen3:8b) copied that text instead of
        // calling a function by the fourth message. Earlier actions now go back as real calls and results.
        // v1.12.0: the earlier captures name real open items; with ask_user a reference to an item that does not exist is a fair question.
        ["after three captures"] = new("mark the quarterly report done", ["Write the quarterly report", "Review PAY-1423 refund flow", "Fix OPS-88 alert noise"],
            [new(TrackerFunctions.SetStatus, Title: "Write the quarterly report", Status: ItemStatus.Done)],
            Earlier: ["call the bank at 4pm", "started PAY-1423", "OPS-88 blocked until infra rotates creds"]),
        // v1.12.0: ambiguous messages ask first (ask_user); clear ones like them must not be slowed down by a question.
        ["asks: missing project key"] = new("add a ticket for the payment retries bug and start it", ["Review PAY-1423 refund flow", "Fix PLAT-298 cache warmup"], [], Asks: true),
        ["asks: two items with the same name"] = new("close the login one", ["Fix login bug", "Fix login test"], [], Asks: true),
        ["asks: move it with no context"] = new("move it to tomorrow", ["Write the quarterly report", "Fix OPS-88 alert noise"], [], Asks: true),
        ["clear: ticket with its key"] = new("add ticket PAY-1501 for the payment retries bug and start it", ["Review PAY-1423 refund flow"],
            [new(TrackerFunctions.CreateItem, Key: "PAY-1501", Status: ItemStatus.Doing)]),
        ["clear: one login item"] = new("close the login one", ["Fix login bug", "Write the quarterly report"], [new(TrackerFunctions.SetStatus, Title: "Fix login bug", Status: ItemStatus.Done)]),
        ["clear: it from the conversation"] = new("move it to tomorrow", ["Fix OPS-88 alert noise"], [new(TrackerFunctions.Reschedule)], Earlier: ["add a task to write the quarterly report"]),
    };

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Model_produces_the_expected_actions(string name)
    {
        var provider = ProviderFromEnvironment();
        Assert.SkipWhen(provider is null, "Set DEVTOOLS_EVAL_PROVIDER, DEVTOOLS_EVAL_MODEL and DEVTOOLS_EVAL_KEY to run the evaluation set.");

        var @case = _cases[name];
        await using var h = new TrackerHarness(new ChatClientFactory(), provider: provider);
        foreach (var title in @case.Existing)
        {
            var item = (await h.Tracker.CreateAsync(new NewItem(title, Status: title.Contains("OPS-88", StringComparison.Ordinal) && name == "unblocked" ? ItemStatus.Blocked : ItemStatus.Todo), TestContext.Current.CancellationToken)).After;
            Assert.NotNull(item);
        }

        foreach (var earlier in @case.Earlier ?? [])
        {
            var before = await h.CaptureAsync(earlier);
            Assert.True(before.State == CaptureState.Completed, $"Earlier \"{earlier}\" ended {before.State}: {before.QuestionsJson}");
        }

        var capture = await h.CaptureAsync(@case.Text);
        if (@case.Asks)
        {
            // Asked before changing anything: waiting, with 1–3 questions and nothing applied.
            Assert.True(capture.State == CaptureState.Waiting, $"Expected ask_user; got {capture.State} with [{string.Join("; ", capture.Actions.Select(a => a.FunctionName))}] \"{capture.ResponseText}\"");
            Assert.DoesNotContain(capture.Actions, a => a.State == ActionState.Applied);
            Assert.NotEmpty(Assert.Single(FollowUps.Rounds(capture)).Questions);
            return;
        }

        Assert.True(capture.State == CaptureState.Completed, $"Expected no question; got {capture.State}: {capture.QuestionsJson}");

        var result = await new ExpectedActionsEvaluator(@case).EvaluateAsync(
            [new ChatMessage(ChatRole.User, @case.Text)], new ChatResponse(new ChatMessage(ChatRole.Assistant, capture.ResponseText ?? "")),
            additionalContext: [new CaptureContext(capture)], cancellationToken: TestContext.Current.CancellationToken);

        var metric = result.Get<BooleanMetric>(ExpectedActionsEvaluator.MetricName);
        Assert.True(metric.Value, metric.Reason);
    }

    private static AiProviderConfig? ProviderFromEnvironment()
    {
        var provider = Environment.GetEnvironmentVariable("DEVTOOLS_EVAL_PROVIDER");
        var model = Environment.GetEnvironmentVariable("DEVTOOLS_EVAL_MODEL");
        var key = Environment.GetEnvironmentVariable("DEVTOOLS_EVAL_KEY");
        if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(model)
            || !Enum.TryParse<AiProvider>(provider, ignoreCase: true, out var parsed)
            || (string.IsNullOrEmpty(key) && AiProviders.RequiresKey(parsed)))
        {
            return null;
        }

        // DEVTOOLS_EVAL_THINKING=off measures a local or OpenAI model with thinking turned off (Settings' switch).
        var thinking = !string.Equals(Environment.GetEnvironmentVariable("DEVTOOLS_EVAL_THINKING"), "off", StringComparison.OrdinalIgnoreCase);
        return new AiProviderConfig(parsed, model, key ?? "", Environment.GetEnvironmentVariable("DEVTOOLS_EVAL_ENDPOINT"), thinking);
    }

    /// <summary>Hands the finished capture (with its recorded actions) to the evaluator.</summary>
    private sealed class CaptureContext(CaptureMessage capture) : EvaluationContext("Capture", new TextContent(capture.Id.ToString()))
    {
        public CaptureMessage Capture { get; } = capture;
    }

    /// <summary>Passes when the applied (or confirm-pending) actions match the expected list, in any order.</summary>
    private sealed class ExpectedActionsEvaluator(Case expected) : IEvaluator
    {
        public const string MetricName = "Expected actions";

        public IReadOnlyCollection<string> EvaluationMetricNames => [MetricName];

        public ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse,
            ChatConfiguration? chatConfiguration = null, IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
        {
            var capture = additionalContext!.OfType<CaptureContext>().Single().Capture;
            var actual = capture.Actions.Where(a => a.State is ActionState.Applied or ActionState.NeedsConfirmation).ToList();
            var missing = new List<string>();
            foreach (var want in expected.Expected)
            {
                var match = actual.FirstOrDefault(a => Matches(a, want));
                if (match is null)
                {
                    missing.Add(want.ToString());
                }
                else
                {
                    actual.Remove(match);
                }
            }

            var ok = missing.Count == 0 && actual.Count == 0;
            var reason = ok
                ? "All expected actions, nothing extra."
                : $"Missing: [{string.Join("; ", missing)}]. Extra: [{string.Join("; ", actual.Select(a => $"{a.FunctionName} {a.AfterJson}"))}].";
            return ValueTask.FromResult(new EvaluationResult(new BooleanMetric(MetricName, ok, reason)));
        }

        private static bool Matches(AppliedAction action, Expect want)
        {
            if (action.FunctionName != want.Function)
            {
                return false;
            }

            var after = ItemSnapshots.Read(action.AfterJson) ?? ItemSnapshots.Read(action.BeforeJson);
            return after is not null
                && (want.Title is null || after.Title == want.Title)
                && (want.Key is null || after.TicketKey == want.Key)
                && (want.Status is null || after.Status == want.Status)
                && (!want.HasDue || after.DueUtc is not null)
                && (want.Priority is null || after.Priority == want.Priority)
                && (want.Estimate is null || after.EstimateMinutes == want.Estimate);
        }
    }
}
