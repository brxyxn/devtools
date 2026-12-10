namespace DevTools.Core.Tracker;

// DEV NOTE: these are the Daily Tracker's domain types. They live in Core (no EF, no UI) and EF Core maps them
// directly in DevTools.Data (DevToolsDbContext.OnModelCreating), so there is no second "entity" copy to keep in
// sync. EF only needs public get/set properties and a parameterless constructor, which plain classes have.
// Go comparison: one struct used both by the business code and by the SQL layer, with the mapping kept outside.

/// <summary>What an item is. Shown as an icon on the row.</summary>
public enum ItemKind
{
    Task,
    Ticket,
    Note,
}

/// <summary>Where an item stands. The status circle cycles through these in this order.</summary>
public enum ItemStatus
{
    Todo,
    Doing,
    Blocked,
    Done,
}

/// <summary>How a capture reached the tracker.</summary>
public enum CaptureSource
{
    Typed,
    Voice,

    /// <summary>"Plan my day": runs <c>plan_day</c>, never changes data.</summary>
    Plan,
}

/// <summary>A task, ticket or note on one day.</summary>
public sealed class Item
{
    public Guid Id { get; set; }
    public ItemKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? Details { get; set; }
    public ItemStatus Status { get; set; }

    /// <summary>Why it is blocked ("waiting on infra"); shown after the title.</summary>
    public string? BlockedNote { get; set; }

    /// <summary>1 (P1, highest) to 3, or null for none.</summary>
    public int? Priority { get; set; }

    /// <summary>The day the item is on now. Moving it to today or carrying it to tomorrow changes this.</summary>
    public DateOnly Day { get; set; }

    /// <summary>
    /// The day the item was first planned for. It does not change when the item is carried over, so the age
    /// ("carried 2d") survives roll-over and "Move to today". <c>reschedule</c> sets both days: it is a new plan.
    /// </summary>
    public DateOnly OriginDay { get; set; }

    public DateTime? DueUtc { get; set; }

    /// <summary>
    /// v1.15.0: how long the whole task should take, in minutes, across all days (not per day); null for none. A
    /// challenge, not a limit: the chip turns amber when over and green with ✓ when finished within it.
    /// </summary>
    public int? EstimateMinutes { get; set; }

    public string? TicketKey { get; set; }
    public string? TicketUrl { get; set; }
    public List<string> Tags { get; set; } = [];

    /// <summary>Position within its day; lower first. Drag and Alt+Shift+↑/↓ rewrite it.</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? DoneUtc { get; set; }

    /// <summary>Soft delete: hidden everywhere, but Undo can bring it back.</summary>
    public DateTime? DeletedUtc { get; set; }

    public bool IsOpen => Status != ItemStatus.Done && DeletedUtc is null;

    /// <summary>A copy of every field, for undo snapshots and for handing items to the UI without sharing the instance.</summary>
    // DEV NOTE: MemberwiseClone copies all fields one level deep (Go: `copy := *item`). The tag list would then be
    // shared, so it gets its own copy.
    public Item Clone()
    {
        var copy = (Item)MemberwiseClone();
        copy.Tags = [.. Tags];
        return copy;
    }
}

/// <summary>One thing the user typed or said, and what the AI did with it.</summary>
public sealed class CaptureMessage
{
    public Guid Id { get; set; }

    /// <summary>The local day the capture belongs to (the rail shows one day).</summary>
    public DateOnly Day { get; set; }

    public CaptureSource Source { get; set; }
    public string Text { get; set; } = "";

    /// <summary>"Claude", "OpenAI", "Azure AI Foundry", or null when it became a plain task without AI.</summary>
    public string? Provider { get; set; }

    public string? Model { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Every change the model asked for, in order, including rejected ones and ones awaiting confirmation. Read-only calls are not recorded.</summary>
    public List<AppliedAction> Actions { get; set; } = [];

    /// <summary>The model's text answer (streamed into the rail while it arrives).</summary>
    public string? ResponseText { get; set; }

    /// <summary>Why the provider call failed. Set only when nothing was changed.</summary>
    public string? ErrorText { get; set; }

    /// <summary>Seconds to wait before retrying (from a 429's Retry-After), when known.</summary>
    public int? RetryAfterSeconds { get; set; }

    /// <summary>The kind of failure, so the rail can point to the right fix.</summary>
    public CaptureError? Error { get; set; }

    public CaptureState State { get; set; }

    /// <summary>
    /// v1.11.0: the user's answer to "roll back what a stopped reply already changed?". Null while the question is
    /// open, and on captures that never asked it (not stopped, or stopped before anything was applied).
    /// </summary>
    public StopResolution? StopResolution { get; set; }

    /// <summary>
    /// v1.12.0: the follow-up questions the AI asked (<c>ask_user</c>), as versioned JSON; null when it never asked.
    /// Read and written through <see cref="FollowUps"/>.
    /// </summary>
    public string? QuestionsJson { get; set; }

    /// <summary>v1.12.0: the user's answers, one list per round of questions, as versioned JSON (<see cref="FollowUps"/>).</summary>
    public string? AnswersJson { get; set; }
}

/// <summary>What the user chose after stopping a reply that had already changed something (v1.11.0).</summary>
public enum StopResolution
{
    /// <summary>Roll back: every applied action was undone, newest first.</summary>
    RolledBack,

    /// <summary>Keep it: the changes stay, each card keeps its Undo.</summary>
    Kept,
}

/// <summary>Lifecycle of a capture.</summary>
public enum CaptureState
{
    /// <summary>Waiting in the queue or talking to the provider.</summary>
    Running,
    Completed,
    Failed,

    /// <summary>
    /// v1.11.0: the user stopped it (Esc / Stop) while it was queued or running. Unlike <see cref="Failed"/>,
    /// actions already applied are kept until the user picks Roll back or Keep (<see cref="CaptureMessage.StopResolution"/>).
    /// </summary>
    Stopped,

    /// <summary>
    /// v1.12.0: the AI asked follow-up questions (<c>ask_user</c>) and waits for the user's answers. Nothing is
    /// running; the answers continue the same capture. Esc / Stop cancels the questions (then it is <see cref="Stopped"/>).
    /// </summary>
    Waiting,
}

/// <summary>Why a provider call failed; decides the hint in the error callout.</summary>
public enum CaptureError
{
    RateLimited,
    Unauthorized,
    Network,
    Timeout,
    Provider,
}

/// <summary>What happened to one function call.</summary>
public enum ActionState
{
    /// <summary>Applied; can be undone (then <see cref="AppliedAction.UndoneUtc"/> is set).</summary>
    Applied,

    /// <summary><c>delete_item</c> waits for the user's Delete / Keep.</summary>
    NeedsConfirmation,

    /// <summary>The user chose Keep on a delete.</summary>
    Declined,

    /// <summary>Refused: unknown item id, over the action limit, or invalid arguments. <see cref="AppliedAction.Detail"/> says why.</summary>
    Rejected,
}

/// <summary>One function call from the model and the item snapshots around it, so it can be undone and redone.</summary>
public sealed class AppliedAction
{
    public Guid CaptureId { get; set; }

    /// <summary>Position within the capture (0-based); the REST undo route uses it.</summary>
    public int Index { get; set; }

    /// <summary><c>create_item</c>, <c>set_status</c>, …</summary>
    public string FunctionName { get; set; } = "";

    public Guid? ItemId { get; set; }
    public ActionState State { get; set; }

    /// <summary>The item before the call (null when the call created it), as JSON.</summary>
    public string? BeforeJson { get; set; }

    /// <summary>The item after the call, as JSON.</summary>
    public string? AfterJson { get; set; }

    public DateTime? UndoneUtc { get; set; }

    /// <summary>A short note: the blocked reason, or why the call was rejected.</summary>
    public string? Detail { get; set; }
}

/// <summary>Copies for handing captures across threads (the worker keeps changing its own instance while streaming).</summary>
public static class CaptureCopies
{
    public static CaptureMessage Copy(CaptureMessage c) => new()
    {
        Id = c.Id,
        Day = c.Day,
        Source = c.Source,
        Text = c.Text,
        Provider = c.Provider,
        Model = c.Model,
        CreatedUtc = c.CreatedUtc,
        ResponseText = c.ResponseText,
        ErrorText = c.ErrorText,
        RetryAfterSeconds = c.RetryAfterSeconds,
        Error = c.Error,
        State = c.State,
        StopResolution = c.StopResolution,
        QuestionsJson = c.QuestionsJson,
        AnswersJson = c.AnswersJson,
        Actions = [.. c.Actions.Select(a => new AppliedAction
        {
            CaptureId = a.CaptureId,
            Index = a.Index,
            FunctionName = a.FunctionName,
            ItemId = a.ItemId,
            State = a.State,
            BeforeJson = a.BeforeJson,
            AfterJson = a.AfterJson,
            UndoneUtc = a.UndoneUtc,
            Detail = a.Detail,
        })],
    };
}
