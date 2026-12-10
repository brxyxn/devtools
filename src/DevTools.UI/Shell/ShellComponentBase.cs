using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Shell;

/// <summary>
/// Base for shell components that show <see cref="ShellState"/>: re-renders whenever it changes and
/// unsubscribes when the component goes away.
/// </summary>
// DEV NOTE: `abstract` = cannot be instantiated, only inherited (no Go equivalent; Go composes by embedding).
// `protected` members are visible to subclasses only. A .razor file inherits it with `@inherits ShellComponentBase`.
public abstract class ShellComponentBase : ComponentBase, IDisposable
{
    [Inject] protected ShellState Shell { get; set; } = default!;

    protected override void OnInitialized() => Shell.Changed += OnShellChanged;

    // DEV NOTE: InvokeAsync queues the re-render on this tab's render queue. Changed can be raised from
    // another component's event handler or a timer; StateHasChanged must run on the renderer's context.
    private void OnShellChanged() => _ = InvokeAsync(StateHasChanged);

    public virtual void Dispose()
    {
        Shell.Changed -= OnShellChanged;
        // DEV NOTE: tells the runtime there is no finalizer work left (analyzer rule CA1816). Classes with a
        // virtual Dispose call it so subclasses that add cleanup stay correct.
        GC.SuppressFinalize(this);
    }
}
