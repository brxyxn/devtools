using DevTools.Core.Shell;

namespace DevTools.UI.Tools.Tracker;

/// <summary>
/// The Daily Tracker's entry in the tool registry: sidebar, palette, shortcut help. Registered with one line in the
/// host (<c>services.AddTool&lt;TrackerTool&gt;()</c>); the page pairs each action with its handler.
/// </summary>
public sealed class TrackerTool : IToolModule
{
    // Action ids: the page matches on these, so they are constants.
    public const string FocusCapture = "focus-capture";
    public const string SendCapture = "send-capture";
    public const string StopReply = "stop-reply";
    public const string Talk = "talk";
    public const string ToggleAssistant = "toggle-assistant";
    public const string NewTask = "new-task";
    public const string UndoAi = "undo-ai";
    public const string PlanDay = "plan-day";
    public const string ShowToday = "view-today";
    public const string ShowPending = "view-pending";
    public const string ShowHistory = "view-history";
    public const string Standup = "standup";
    public const string MarkDone = "mark-done";
    public const string AddKey = "add-key";
    public const string Next = "next-item";
    public const string Previous = "previous-item";
    public const string StatusTodo = "status-todo";
    public const string StatusDoing = "status-doing";
    public const string StatusBlocked = "status-blocked";
    public const string Edit = "edit-item";
    public const string MoveUp = "move-up";
    public const string MoveDown = "move-down";
    public const string CarryTomorrow = "carry-tomorrow";
    public const string ShowTime = "view-time";
    public const string EditTime = "edit-time";

    public static readonly KeyChord NewTaskKeys = new("N");

    public string Id => "tracker";
    public string Title => "Daily Tracker";
    public string Description => "Say or type what happened — AI turns it into tasks and tickets";
    public string Group => "Productivity";
    public string Icon => "tracker";
    public string Route => "/tools/tracker";
    public int Order => 10;

    // DEV NOTE: palette order follows the spec's "Command palette actions" list; the item shortcuts come after.
    // Single letters only fire outside text fields (the shell's rule); Mod+Enter and Mod+J fire inside the composer.
    public IReadOnlyList<ToolAction> Actions { get; } =
    [
        new(FocusCapture, "Focus Assistant message box", "edit", new KeyChord("/")),
        new(SendCapture, "Send message to Assistant", "send", new KeyChord("Mod+Enter"), InTextFields: true),
        // v1.11.0: listed only while a reply runs (TrackerPage.VisibleActions). No key here: Esc is reserved by the
        // shell (ToolRegistry refuses it — it closes overlays), so tracker.js handles Esc itself and the shortcut help
        // lists it under "Daily Tracker — Assistant".
        new(StopReply, "Stop the Assistant's reply", "stop", null),
        new(ToggleAssistant, "Show / hide Assistant", "sparkles", new KeyChord("Mod+J"), InTextFields: true),
        new(Talk, "Hold to talk (voice capture)", "mic", new KeyChord("Alt+M"), InTextFields: true),
        // v1.14.0: Ctrl+N / ⌘N too in the desktop window, also while typing in the composer (it has a modifier). N stays.
        new(NewTask, "New task (manual, no AI)", "plus", NewTaskKeys, DesktopKeys: DesktopKeyboard.New),
        new(UndoAi, "Undo last AI action", "undo", new KeyChord("Mod+Z"), Undoable: true),
        new(PlanDay, "Ask AI to plan my day", "sparkles", null),
        new(ShowToday, "Show Today", "tracker", null),
        new(ShowPending, "Show Pending / carried over", "carry", null),
        new(ShowHistory, "Show History", "history", null),
        new(Standup, "Generate stand-up summary", "note", new KeyChord("Mod+Shift+U")),
        // v1.15.0: listed only while time tracking is on (TrackerPage.VisibleActions). Like the other tabs, the report
        // has no key of its own.
        new(ShowTime, "Show time report", "clock", null),
        new(MarkDone, "Mark selected item done", "check", new KeyChord("X")),
        new(AddKey, "Add AI provider key", "key", null),
        new(Next, "Next item", "arrow-down", new KeyChord("J")),
        new(Previous, "Previous item", "arrow-up", new KeyChord("K")),
        new(StatusTodo, "Set status: to do", "circle", new KeyChord("1")),
        new(StatusDoing, "Set status: doing", "circle-dot", new KeyChord("2")),
        new(StatusBlocked, "Set status: blocked", "circle-slash", new KeyChord("3")),
        new(Edit, "Edit selected item", "edit", new KeyChord("E")),
        new(EditTime, "Edit time of selected item", "clock", new KeyChord("T")),
        new(MoveUp, "Move item up", "arrow-up", new KeyChord("Alt+Shift+ArrowUp")),
        new(MoveDown, "Move item down", "arrow-down", new KeyChord("Alt+Shift+ArrowDown")),
        new(CarryTomorrow, "Carry selected item to tomorrow", "carry", new KeyChord("Mod+Shift+ArrowRight")),
    ];

    /// <summary>Keys handled inside the page (no palette entry): text-box keys, hold-to-talk release, G then T.</summary>
    public IReadOnlyList<ShortcutGroup> Shortcuts { get; } =
    [
        new("Daily Tracker — Assistant", [
            new ShortcutRow("Send (in the message box)", new KeyChord("Enter")),
            new ShortcutRow("New line", new KeyChord("Shift+Enter")),
            new ShortcutRow("Stop the reply (while it runs)", new KeyChord("Escape")),
            // v1.12.0: follow-up questions. No number keys: Alt+1–Alt+0 are the shell's "go to tool".
            new ShortcutRow("Into a question's options (empty message box)", new KeyChord("ArrowUp")),
            new ShortcutRow("Next / previous option", new KeyChord("ArrowDown")),
            new ShortcutRow("Pick the focused option", new KeyChord("Enter")),
            new ShortcutRow("Cancel the questions", new KeyChord("Escape")),
            new ShortcutRow("Hold to talk — release to stop", new KeyChord("Alt+M")),
            new ShortcutRow("Cancel recording", new KeyChord("Escape")),
            new ShortcutRow("Close the Assistant drawer (narrow window)", new KeyChord("Escape")),
        ]),
        new("Daily Tracker — views", [
            new ShortcutRow("Show Today (G, then T)", new KeyChord("G / T")),
        ]),
    ];
}
