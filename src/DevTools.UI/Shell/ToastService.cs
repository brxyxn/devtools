namespace DevTools.UI.Shell;

/// <summary>A message in the bottom-right corner, optionally with Undo.</summary>
/// <param name="Id">Unique per tab.</param>
/// <param name="Message">The text.</param>
/// <param name="Icon">Icon name.</param>
/// <param name="Undo">What Undo does; null for no Undo button.</param>
/// <param name="Highlight">v1.15.0: a part of <paramref name="Message"/> shown in the tone's colour ("20m under").</param>
/// <param name="Tone">v1.15.0: "ok" colours the icon and the highlight green; null keeps them neutral.</param>
public sealed record Toast(int Id, string Message, string Icon, Func<Task>? Undo, string? Highlight = null, string? Tone = null);

/// <summary>
/// Shows toasts for one browser tab. Any component or tool can inject it:
/// <c>Toasts.Show("Copied")</c>, or <c>Toasts.Show("Deleted 3 rows", undo: RestoreAsync)</c>.
/// </summary>
public sealed class ToastService
{
    /// <summary>How long a toast stays up.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    private readonly List<Toast> _toasts = [];
    private int _nextId;

    public IReadOnlyList<Toast> Items => _toasts;

    /// <summary>The newest toast that offers Undo; Mod+Z undoes it while it is visible.</summary>
    public Toast? LatestUndoable => _toasts.LastOrDefault(t => t.Undo is not null);

    public event Action? Changed;

    public void Show(string message, string icon = "check-circle", Func<Task>? undo = null, TimeSpan? duration = null, string? highlight = null, string? tone = null)
    {
        var toast = new Toast(++_nextId, message, icon, undo, highlight, tone);
        _toasts.Add(toast);
        Changed?.Invoke();

        // DEV NOTE: fire-and-forget — start the timer and do not await it (`_ =` discards the Task on purpose,
        // like calling an async function without `await` in TS). Unlike `go func(){...}()` it does not start a
        // thread: `await Task.Delay` resumes on the caller's SynchronizationContext — in Blazor that is the tab's
        // one-at-a-time render queue, so the list is never touched by two threads at once.
        _ = DismissLaterAsync(toast.Id, duration ?? Duration);
    }

    public void Dismiss(int id)
    {
        if (_toasts.RemoveAll(t => t.Id == id) > 0)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Runs the toast's Undo, removes it and confirms with an "Undone" toast.</summary>
    public async Task UndoAsync(int id)
    {
        var toast = _toasts.FirstOrDefault(t => t.Id == id);
        if (toast?.Undo is null)
        {
            return;
        }

        Dismiss(id);
        await toast.Undo();
        Show("Undone", icon: "undo");
    }

    private async Task DismissLaterAsync(int id, TimeSpan after)
    {
        await Task.Delay(after);
        Dismiss(id);
    }
}
