using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DevTools.Core.Tracker;
using Microsoft.Extensions.AI;

namespace DevTools.AI;

/// <summary>
/// The functions the model may call for one capture (the table in the spec), as <see cref="AIFunction"/>s. Every
/// call is recorded on the capture as an <see cref="AppliedAction"/> with before/after snapshots, so the rail can
/// show it as a card and Undo can restore the item exactly.
/// </summary>
/// <remarks>
/// Guardrails: unknown ids are rejected (and shown in the rail), at most <see cref="MaxActions"/> changes per capture,
/// <c>delete_item</c> never deletes — it asks the user through a confirm card.
/// </remarks>
// DEV NOTE: AIFunctionFactory.Create reads a method's parameters, their types and [Description] attributes and
// builds the JSON schema the model sees — like generating an OpenAPI schema from a Go struct with tags. When the
// model calls a function, FunctionInvokingChatClient parses the JSON arguments, calls the C# method and sends the
// return value back to the model.
public sealed class TrackerFunctions(CaptureMessage capture, TrackerService tracker, Action onChange, CancellationToken stop = default)
{
    public const int MaxActions = 20;

    public const string CreateItem = "create_item";
    public const string UpdateItem = "update_item";
    public const string SetStatus = "set_status";
    public const string Reschedule = "reschedule";
    public const string LinkTicket = "link_ticket";
    public const string ListItems = "list_items";
    public const string PlanDay = "plan_day";
    public const string DeleteItem = "delete_item";
    public const string AskUser = "ask_user";

    /// <summary>v1.12.0: what <c>ask_user</c> answers after <see cref="FollowUps.MaxRounds"/> rounds.</summary>
    public const string NoMoreQuestions = "Ask no more questions; act on what you have.";

    /// <summary>v1.12.0: the questions this request asked (the capture then waits for the user), or null.</summary>
    public IReadOnlyList<FollowUpQuestion>? Asked { get; private set; }

    /// <summary>All functions, or only the read-only ones ("Plan my day" must not change data).</summary>
    public IList<AITool> Tools(bool readOnly = false)
    {
        // DEV NOTE: a method group (CreateItemAsync) passed as a Delegate: C# 10+ infers its delegate type, so no
        // explicit Func<...> is needed. Same as passing a method value `t.CreateItem` in Go.
        var list = new List<AITool>
        {
            AIFunctionFactory.Create(ListItemsAsync, ListItems, "Lists tracker items. Read-only."),
            AIFunctionFactory.Create(PlanDayAsync, PlanDay, "Returns today's open items with status, priority, due time and age, to suggest an order of work. Read-only; changes nothing."),
        };
        if (!readOnly)
        {
            list.AddRange(
            [
                AIFunctionFactory.Create(CreateItemAsync, CreateItem, "Creates a new item (task, ticket or note), on today unless 'due' is on another day."),
                AIFunctionFactory.Create(UpdateItemAsync, UpdateItem, "Edits fields of an existing item. Omit fields that do not change."),
                AIFunctionFactory.Create(SetStatusAsync, SetStatus, "Sets an item's status: todo, doing, blocked or done. For blocked, put the reason in 'note'."),
                AIFunctionFactory.Create(RescheduleAsync, Reschedule, "Moves an item to another day."),
                AIFunctionFactory.Create(LinkTicketAsync, LinkTicket, "Attaches a ticket key (and optional URL) to an item."),
                AIFunctionFactory.Create(DeleteItemAsync, DeleteItem, "Asks the user to confirm deleting an item. The app shows a confirm card; the item is only deleted if the user agrees."),
                new AskUserFunction(this),
            ]);
        }

        return list;
    }

    // ---- functions -----------------------------------------------------------------------------------------

    public async Task<string> CreateItemAsync(
        [Description("task, ticket or note")] string kind,
        [Description("Short title, without the ticket key")] string title,
        [Description("Longer details, optional")] string? details = null,
        [Description("todo, doing, blocked or done; default todo")] string? status = null,
        [Description("1 (highest) to 3")] int? priority = null,
        [Description("Local due date-time as ISO 8601, e.g. 2026-12-02T14:00, or a time like 14:00 for today")] string? due = null,
        [Description("Ticket key such as PAY-1423")] string? ticketKey = null,
        [Description("Ticket URL if the user gave one")] string? ticketUrl = null,
        [Description("Tags without #")] string[]? tags = null,
        [Description("Reason when status is blocked")] string? blockedNote = null,
        [Description("How long the whole task should take, in minutes, when the user says so (\"about 30 min\" = 30, \"2 hours\" = 120)")] int? estimateMinutes = null)
    {
        if (LimitReached(CreateItem, null) is { } limit)
        {
            return limit;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            return Reject(CreateItem, null, "A title is required.");
        }

        var dueUtc = ParseDue(due);
        ThrowIfStopped();
        var change = await tracker.CreateAsync(new NewItem(
            title,
            ParseKind(kind),
            details,
            ParseStatus(status) ?? ItemStatus.Todo,
            priority,
            dueUtc is { } d ? TrackerDays.DayOf(d, tracker.Clock) : null,
            dueUtc,
            TicketKeys.IsKey(ticketKey?.Trim().ToUpperInvariant()) ? ticketKey!.Trim().ToUpperInvariant() : null,
            ticketUrl,
            tags,
            blockedNote,
            estimateMinutes is > 0 ? estimateMinutes : null));
        return Applied(CreateItem, change, null);
    }

    public Task<string> UpdateItemAsync(
        [Description("Item id from the list")] string id,
        [Description("New title")] string? title = null,
        [Description("New details")] string? details = null,
        [Description("task, ticket or note")] string? kind = null,
        [Description("1 (highest) to 3, or 0 to clear")] int? priority = null,
        [Description("Local due date-time as ISO 8601, or a time like 14:00 for today; empty string clears it")] string? due = null,
        [Description("Replaces the tags")] string[]? tags = null,
        [Description("How long the whole task should take, in minutes; 0 clears the estimate")] int? estimateMinutes = null) =>
        ChangeAsync(UpdateItem, id, null, item => tracker.UpdateAsync(item, new ItemPatch(
            Title: title,
            Kind: kind is null ? null : ParseKind(kind),
            Details: details,
            Priority: priority,
            DueUtc: ParseDue(due),
            ClearDue: due is { Length: 0 },
            Tags: tags,
            EstimateMinutes: estimateMinutes is >= 0 ? estimateMinutes : null)));

    public Task<string> SetStatusAsync(
        [Description("Item id from the list")] string id,
        [Description("todo, doing, blocked or done")] string status,
        [Description("Why it is blocked, or a short note")] string? note = null)
    {
        var parsed = ParseStatus(status);
        return parsed is null
            ? Task.FromResult(Reject(SetStatus, null, $"Unknown status '{status}'. Use todo, doing, blocked or done."))
            : ChangeAsync(SetStatus, id, parsed == ItemStatus.Blocked ? note : null, item => tracker.SetStatusAsync(item, parsed.Value, note));
    }

    public Task<string> RescheduleAsync(
        [Description("Item id from the list")] string id,
        [Description("Day as yyyy-MM-dd")] string day) =>
        DateOnly.TryParse(day, CultureInfo.InvariantCulture, out var parsed)
            ? ChangeAsync(Reschedule, id, null, item => tracker.RescheduleAsync(item, parsed))
            : Task.FromResult(Reject(Reschedule, null, $"'{day}' is not a date (yyyy-MM-dd)."));

    public Task<string> LinkTicketAsync(
        [Description("Item id from the list")] string id,
        [Description("Ticket key such as PAY-1423")] string key,
        [Description("Ticket URL, optional")] string? url = null)
    {
        var clean = key.Trim().ToUpperInvariant();
        return TicketKeys.IsKey(clean)
            ? ChangeAsync(LinkTicket, id, null, item => tracker.LinkTicketAsync(item, clean, url))
            : Task.FromResult(Reject(LinkTicket, null, $"'{key}' is not a ticket key like PAY-1423."));
    }

    public async Task<string> ListItemsAsync(
        [Description("open (default), today, pending, done, all, or text to search for")] string? filter = null)
    {
        var today = tracker.Today;
        IEnumerable<Item> items = (filter ?? "open").Trim().ToLowerInvariant() switch
        {
            "open" or "" => await tracker.OpenItemsAsync(),
            "today" => await tracker.DayAsync(today),
            "pending" => await tracker.PendingAsync(),
            "done" => (await tracker.QueryAsync(new ItemQuery(From: today.AddDays(-14), To: today))).Where(i => i.Status == ItemStatus.Done),
            "all" => await tracker.QueryAsync(new ItemQuery(From: today.AddDays(-14), Limit: 200)),
            var text => (await tracker.QueryAsync(new ItemQuery(From: today.AddDays(-60)))).Where(i => TrackerViews.Matches(i, text)),
        };
        return Describe(items.Take(200), today);
    }

    public async Task<string> PlanDayAsync()
    {
        var today = tracker.Today;
        var open = (await tracker.OpenItemsAsync()).Where(i => i.Day == today || i.Status != ItemStatus.Done);
        return Describe(open, today);
    }

    public async Task<string> DeleteItemAsync([Description("Item id from the list")] string id)
    {
        if (LimitReached(DeleteItem, null) is { } limit)
        {
            return limit;
        }

        var item = await ResolveAsync(id);
        if (item is null)
        {
            return Reject(DeleteItem, null, $"Unknown item id '{id}'.");
        }

        ThrowIfStopped();
        Record(new AppliedAction { FunctionName = DeleteItem, ItemId = item.Id, State = ActionState.NeedsConfirmation, BeforeJson = ItemSnapshots.Write(item) });
        return $"The user is asked to confirm deleting \"{item.Title}\". Do not call delete_item again for it.";
    }

    /// <summary>
    /// v1.12.0 <c>ask_user</c>: checks the questions and, when they are valid, stores them on the capture and ends the
    /// model's turn. Invalid arguments come back to the model as an error result so it can try again (no exception).
    /// </summary>
    public string AskUserCall(JsonElement? questions)
    {
        if (FollowUps.Rounds(capture).Count >= FollowUps.MaxRounds)
        {
            return NoMoreQuestions;
        }

        if (Asked is not null)
        {
            return "Error: questions were already asked in this turn. Wait for the answers.";
        }

        var (parsed, error) = ParseQuestions(questions);
        if (error is not null)
        {
            return "Error: " + error + " Call ask_user again with valid questions, or act without asking.";
        }

        ThrowIfStopped();
        FollowUps.Ask(capture, parsed!);
        Asked = parsed;
        onChange();
        return "The questions are shown to the user. Stop here: their answers come in the next message.";
    }

    /// <summary>
    /// Reads ask_user's <c>questions</c> leniently (small models send options as plain strings, or the whole array
    /// as a JSON string), then checks the limits: 1–3 questions, 2–4 options, labels of at most 80 characters.
    /// </summary>
    internal static (List<FollowUpQuestion>? Questions, string? Error) ParseQuestions(JsonElement? json)
    {
        if (json is not { } root)
        {
            return (null, "'questions' is required.");
        }

        if (root.ValueKind == JsonValueKind.String && root.GetString() is { } text)
        {
            try
            {
                root = JsonDocument.Parse(text).RootElement;
            }
            catch (JsonException)
            {
                return (null, "'questions' must be an array.");
            }
        }

        // One question object on its own: accept it as a list of one.
        if (root.ValueKind == JsonValueKind.Object)
        {
            root = JsonSerializer.SerializeToElement(new[] { root });
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            return (null, "'questions' must be an array.");
        }

        var count = root.GetArrayLength();
        if (count is < 1 or > FollowUps.MaxQuestions)
        {
            return (null, $"Ask 1 to {FollowUps.MaxQuestions} questions (got {count}).");
        }

        var list = new List<FollowUpQuestion>();
        foreach (var q in root.EnumerateArray())
        {
            var n = list.Count + 1;
            var question = q.ValueKind == JsonValueKind.Object ? Text(q, "question") ?? Text(q, "text") : null;
            if (string.IsNullOrWhiteSpace(question))
            {
                return (null, $"Question {n} has no 'question' text.");
            }

            if (question.Length > FollowUps.MaxQuestionLength)
            {
                return (null, $"Question {n} is longer than {FollowUps.MaxQuestionLength} characters.");
            }

            if (!q.TryGetProperty("options", out var opts) || opts.ValueKind != JsonValueKind.Array)
            {
                return (null, $"Question {n} needs an 'options' array.");
            }

            var options = new List<FollowUpOption>();
            foreach (var o in opts.EnumerateArray())
            {
                var (label, detail) = o.ValueKind switch
                {
                    JsonValueKind.String => (o.GetString(), null),
                    JsonValueKind.Object => (Text(o, "label") ?? Text(o, "text"), Text(o, "detail")),
                    _ => (null, null),
                };
                if (string.IsNullOrWhiteSpace(label))
                {
                    return (null, $"Question {n}: every option needs a 'label'.");
                }

                if (label.Length > FollowUps.MaxLabelLength)
                {
                    return (null, $"Question {n}: option labels must be at most {FollowUps.MaxLabelLength} characters.");
                }

                options.Add(new FollowUpOption(label.Trim(), string.IsNullOrWhiteSpace(detail) ? null : Clip(detail.Trim(), FollowUps.MaxLabelLength)));
            }

            if (options.Count is < FollowUps.MinOptions or > FollowUps.MaxOptions)
            {
                return (null, $"Question {n} needs {FollowUps.MinOptions} to {FollowUps.MaxOptions} options (got {options.Count}). Free text is always allowed, so do not add an \"other\" option.");
            }

            list.Add(new FollowUpQuestion(question.Trim(), options));
        }

        return (list, null);

        static string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ---- system prompt -------------------------------------------------------------------------------------

    /// <summary>The system message: date, time zone, rules, and the open items (at most 200) with their ids.</summary>
    public static string SystemPrompt(IReadOnlyList<Item> openItems, TimeProvider clock, CaptureSource source)
    {
        var now = clock.GetLocalNow();
        var zone = clock.LocalTimeZone;
        var text = new StringBuilder();
        text.AppendLine("You are the assistant inside a personal daily work tracker. Turn what the user says into tracker changes by calling the functions.");
        text.AppendLine(CultureInfo.InvariantCulture, $"Today is {now:dddd yyyy-MM-dd}; local time {now:HH:mm}; time zone {zone.Id} (UTC{now:zzz}).");
        text.AppendLine();
        text.AppendLine("Rules:");
        text.AppendLine("- Refer to existing items by the ids below. Never invent ids. If the user means an existing item (same ticket key or title), change it instead of creating a duplicate.");
        text.AppendLine("- Ticket keys look like PAY-1423: an upper-case prefix, a dash, a number. Put them in ticketKey, not in the title.");
        text.AppendLine("- \"started X\" or \"working on X\" means status doing; \"finished X\" means done; \"X blocked until Y\" means blocked with note Y.");
        text.AppendLine("- Times such as \"at 2pm\" become a due time today (local ISO, e.g. " + now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T14:00).");
        text.AppendLine("- When the user says how long something should take (\"about 30 min\", \"should be a 2-hour job\"), set estimateMinutes for the whole task (30, 120). Never guess an estimate they did not give.");
        text.AppendLine("- Deleting always needs the user's confirmation; call delete_item once and the app asks them.");
        text.AppendLine("- To change anything you must call the functions. Describing a change in your reply does not apply it; never write function calls or their results as text.");
        text.AppendLine("- When done, reply with one short sentence. No lists, no markdown.");
        if (source != CaptureSource.Plan)
        {
            // v1.12.0: when to ask instead of guessing.
            text.AppendLine("- If a wrong guess would create or change the wrong thing, call ask_user before changing anything. Ask when:");
            text.AppendLine("  - the user wants a new ticket but gave no ticket key: never invent a key or number; ask which project, with the key prefixes from the open items as options plus \"No key — a plain task\";");
            text.AppendLine("  - two or more open items match the words equally well: ask which one, with their titles as options;");
            text.AppendLine("  - \"it\" or \"that\" has nothing earlier today to refer to and several open items could be meant.");
            text.AppendLine("- Give 2–4 short options; the user can also type an answer. Do not ask what the open items or today's conversation already answer, and do not ask when the message is clear: act. At most 3 questions per ask_user call, the most important first. After ask_user, stop: the answers come in the next message.");
        }

        text.AppendLine("- Earlier messages of today are context only; the open items below are the current truth. Words like \"it\", \"that ticket\" or \"the review\" refer to that conversation.");
        if (source == CaptureSource.Voice)
        {
            text.AppendLine("- The text was transcribed from speech: ticket keys may be spelled out (\"pay fourteen twenty three\" is PAY-1423).");
        }

        if (source == CaptureSource.Plan)
        {
            text.AppendLine("- This is a planning request: call plan_day, then suggest an order of work in at most five short sentences. Change nothing.");
        }

        text.AppendLine();
        text.AppendLine("Open items (id | kind | status | title | ticket | due | priority | day [| estimate]):");
        text.Append(Describe(openItems, TrackerDays.Today(clock), clock));
        return text.ToString();
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private int Changes => capture.Actions.Count(a => a.State is ActionState.Applied or ActionState.NeedsConfirmation);

    private async Task<string> ChangeAsync(string function, string id, string? detail, Func<Guid, Task<ItemChange>> change)
    {
        if (LimitReached(function, null) is { } limit)
        {
            return limit;
        }

        var item = await ResolveAsync(id);
        if (item is null)
        {
            return Reject(function, null, $"Unknown item id '{id}'.");
        }

        ThrowIfStopped();
        try
        {
            return Applied(function, await change(item.Id), detail);
        }
        catch (UnknownItemException)
        {
            return Reject(function, item.Id, $"Unknown item id '{id}'.");
        }
        catch (ArgumentException ex)
        {
            return Reject(function, item.Id, ex.Message);
        }
    }

    /// <summary>An id from the list, or a ticket key of an open item (models often answer with the key).</summary>
    private async Task<Item?> ResolveAsync(string id)
    {
        if (Guid.TryParse(id.Trim(), out var guid))
        {
            var item = await tracker.GetAsync(guid);
            return item is { DeletedUtc: null } ? item : null;
        }

        var key = id.Trim().ToUpperInvariant();
        return TicketKeys.IsKey(key) ? (await tracker.OpenItemsAsync()).FirstOrDefault(i => i.TicketKey == key) : null;
    }

    /// <summary>
    /// v1.11.0: checked right before each write. A write already started is not interrupted (the tracker calls get
    /// no token), so the stop takes effect between function calls and nothing new is applied after it.
    /// </summary>
    // DEV NOTE: the same "check the context before the next step" as `if err := ctx.Err(); err != nil { return err }`
    // in Go (TS: `signal.throwIfAborted()`). FunctionInvokingChatClient lets an OperationCanceledException through when
    // its own token is cancelled, so the whole tool loop ends instead of reporting an error back to the model.
    private void ThrowIfStopped() => stop.ThrowIfCancellationRequested();

    private string? LimitReached(string function, Guid? itemId) =>
        Changes >= MaxActions ? Reject(function, itemId, $"Limit of {MaxActions} changes per capture reached; nothing more was changed.") : null;

    private string Applied(string function, ItemChange change, string? detail)
    {
        Record(new AppliedAction
        {
            FunctionName = function,
            ItemId = change.After.Id,
            State = ActionState.Applied,
            BeforeJson = ItemSnapshots.Write(change.Before),
            AfterJson = ItemSnapshots.Write(change.After),
            Detail = detail,
        });
        return $"OK: {function} applied to item {change.After.Id} \"{change.After.Title}\".";
    }

    private string Reject(string function, Guid? itemId, string reason)
    {
        Record(new AppliedAction { FunctionName = function, ItemId = itemId, State = ActionState.Rejected, Detail = reason });
        return "Error: " + reason;
    }

    private void Record(AppliedAction action)
    {
        action.CaptureId = capture.Id;
        action.Index = capture.Actions.Count;
        capture.Actions.Add(action);
        onChange();
    }

    private DateTime? ParseDue(string? due)
    {
        if (string.IsNullOrWhiteSpace(due))
        {
            return null;
        }

        var text = due.Trim();
        if (TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time))
        {
            return TrackerDays.ToUtc(tracker.Today, time, tracker.Clock);
        }

        // DEV NOTE: DateTimeStyles.AssumeLocal would use the *machine's* zone; the tracker's zone comes from the
        // TimeProvider, so parse without a zone and convert explicitly. A value with an offset ("…Z", "+01:00") is
        // honoured as given.
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset) && HasOffset(text))
        {
            return withOffset.UtcDateTime;
        }

        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? TrackerDays.ToUtc(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), tracker.Clock)
            : null;
    }

    private static bool HasOffset(string text) =>
        text.EndsWith('Z') || (text.Length > 6 && text[^6] is '+' or '-' && text[^3] == ':');

    private static ItemKind ParseKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "ticket" => ItemKind.Ticket,
        "note" => ItemKind.Note,
        _ => ItemKind.Task,
    };

    private static ItemStatus? ParseStatus(string? status) => status?.Trim().ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal) switch
    {
        null or "" => null,
        "todo" or "to-do" or "open" => ItemStatus.Todo,
        "doing" or "inprogress" or "in-progress" or "started" => ItemStatus.Doing,
        "blocked" => ItemStatus.Blocked,
        "done" or "finished" or "complete" or "completed" => ItemStatus.Done,
        _ => null,
    };

    private string Describe(IEnumerable<Item> items, DateOnly today) => Describe(items, today, tracker.Clock);

    private static string Describe(IEnumerable<Item> items, DateOnly today, TimeProvider clock)
    {
        var text = new StringBuilder();
        foreach (var i in items)
        {
            var due = i.DueUtc is { } d ? TrackerDays.ToLocal(d, clock).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "-";
            var age = TrackerDays.Age(i.OriginDay, today);
            text.Append(CultureInfo.InvariantCulture,
                $"{i.Id} | {i.Kind.ToString().ToLowerInvariant()} | {i.Status.ToString().ToLowerInvariant()}{(i.BlockedNote is { } n ? $" ({n})" : "")} | {i.Title} | {i.TicketKey ?? "-"} | {due} | {(i.Priority is { } p ? $"P{p}" : "-")} | {i.Day:yyyy-MM-dd}{(age > 0 ? $" (carried {age}d)" : "")}{(i.EstimateMinutes is { } est ? $" | estimate {est} min" : "")}");
            text.AppendLine();
        }

        return text.Length == 0 ? "(none)\n" : text.ToString();
    }
}

/// <summary>
/// v1.12.0 <c>ask_user</c> as a hand-written <see cref="AIFunction"/>: its JSON schema is spelled out (an array of
/// question objects with nested options), and its arguments are read leniently instead of being bound to C# types, so
/// a malformed call becomes an error result for the model rather than a generic "function failed".
/// </summary>
// DEV NOTE: AIFunctionFactory.Create builds a function from a method by reflection; subclassing AIFunction is the
// manual route, like implementing an interface by hand in Go instead of using a code generator. Setting
// FunctionInvocationContext.Terminate ends FunctionInvokingChatClient's loop after this call: the model gets no
// further round, so the request ends and the capture waits for the user.
internal sealed class AskUserFunction(TrackerFunctions functions) : AIFunction
{
    private static readonly JsonElement _schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "questions": {
              "type": "array",
              "minItems": 1,
              "maxItems": 3,
              "description": "1 to 3 questions, the most important first. They are shown one at a time.",
              "items": {
                "type": "object",
                "properties": {
                  "question": { "type": "string", "description": "A short question, e.g. Which project should the ticket go in?" },
                  "options": {
                    "type": "array",
                    "minItems": 2,
                    "maxItems": 4,
                    "description": "2 to 4 likely answers. The user can always type their own instead.",
                    "items": {
                      "type": "object",
                      "properties": {
                        "label": { "type": "string", "description": "The answer, at most 80 characters, e.g. PAY" },
                        "detail": { "type": "string", "description": "Optional short hint shown next to it, e.g. Payments" }
                      },
                      "required": ["label"]
                    }
                  }
                },
                "required": ["question", "options"]
              }
            }
          },
          "required": ["questions"]
        }
        """).RootElement.Clone();

    public override string Name => TrackerFunctions.AskUser;

    public override string Description =>
        "Asks the user follow-up questions before changing anything, when a wrong guess would create or change the wrong thing. Ends your turn; the answers come in the next message.";

    public override JsonElement JsonSchema => _schema;

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        arguments.TryGetValue("questions", out var raw);
        var result = functions.AskUserCall(ToJson(raw));
        if (functions.Asked is not null && FunctionInvokingChatClient.CurrentContext is { } context)
        {
            context.Terminate = true;
        }

        return ValueTask.FromResult<object?>(result);
    }

    // Provider clients hand over JsonElements; the scripted test client hands over plain .NET objects.
    private static JsonElement? ToJson(object? value) => value switch
    {
        null => null,
        JsonElement e => e,
        string s => JsonSerializer.SerializeToElement(s),
        _ => JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions),
    };
}
