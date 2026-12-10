namespace DevTools.Core.Shell;

/// <summary>
/// The contract every tool implements. The sidebar, command palette, shortcut help and Alt+1…0 jumps are all
/// generated from the registered modules, so adding a tool never touches shell code.
/// Register one with <c>services.AddTool&lt;MyTool&gt;()</c>.
/// </summary>
// DEV NOTE: a C# interface lists members a class must implement — like a Go interface, except a class has to
// say `: IToolModule` explicitly (nominal typing), where Go satisfies interfaces implicitly (structural).
// `{ get; }` is a read-only property: callers can read it, only the implementing class decides the value.
public interface IToolModule
{
    /// <summary>Stable id, also used as the tool-state key: <c>"diff"</c>.</summary>
    string Id { get; }

    /// <summary>Sidebar and palette label: <c>"Diff Viewer"</c>.</summary>
    string Title { get; }

    /// <summary>One line under the title in the top bar, palette and Home grid.</summary>
    string Description { get; }

    /// <summary>Sidebar group heading: <c>"Text"</c>. Groups appear in order of their first tool.</summary>
    string Group { get; }

    /// <summary>Icon name from <c>DevTools.UI/Shell/Icons.cs</c>.</summary>
    string Icon { get; }

    /// <summary>Page route, matching the page's <c>@page</c> directive: <c>"/tools/diff"</c>.</summary>
    string Route { get; }

    /// <summary>Sort order in the sidebar, Home grid and Alt+1…0 jumps (then by title).</summary>
    int Order { get; }

    /// <summary>Commands shown in the palette while this tool is open; those with <see cref="ToolAction.Keys"/> are bound to the keyboard.</summary>
    IReadOnlyList<ToolAction> Actions { get; }

    /// <summary>Extra rows for the shortcut help (F1), e.g. mouse gestures or keys handled inside a component.</summary>
    IReadOnlyList<ShortcutGroup> Shortcuts { get; }
}

/// <summary>A command: a palette entry and, when <paramref name="Keys"/> is set, a keyboard shortcut.</summary>
/// <param name="Id">Unique within its tool (or among the global actions).</param>
/// <param name="Label">Palette text: "Format document".</param>
/// <param name="Icon">Icon name; null falls back to a generic bolt.</param>
/// <param name="Keys">The shortcut, or null for palette-only actions.</param>
/// <param name="InTextFields">Fire even while typing in an input. Shortcuts with Mod/Alt or a function key always do.</param>
/// <param name="Undoable">The action offers Undo through a toast.</param>
/// <param name="DesktopKeys">
/// Extra shortcut in the desktop window only (v1.14.0: <c>Ctrl+N</c> for New, which browsers keep for "new window").
/// There it is shown instead of <paramref name="Keys"/>, and both are bound.
/// </param>
public sealed record ToolAction(string Id, string Label, string? Icon, KeyChord? Keys, bool InTextFields = false, bool Undoable = false, KeyChord? DesktopKeys = null)
{
    /// <summary>The keys to show: <see cref="DesktopKeys"/> in the desktop window when set, otherwise <see cref="Keys"/>.</summary>
    public KeyChord? KeysFor(bool desktopKeyboard) => desktopKeyboard && DesktopKeys is not null ? DesktopKeys : Keys;

    /// <summary>Every shortcut to bind: <see cref="Keys"/>, plus <see cref="DesktopKeys"/> in the desktop window.</summary>
    // DEV NOTE: an iterator (`yield return`) is a lazy sequence, like a Go func that sends on a channel or a TS generator.
    public IEnumerable<KeyChord> BoundKeys(bool desktopKeyboard)
    {
        if (Keys is not null)
        {
            yield return Keys;
        }

        if (desktopKeyboard && DesktopKeys is not null)
        {
            yield return DesktopKeys;
        }
    }
}

/// <summary>A titled block of rows in the shortcut help dialog.</summary>
public sealed record ShortcutGroup(string Title, IReadOnlyList<ShortcutRow> Rows);

/// <summary>One row in the shortcut help: what it does and which keys.</summary>
public sealed record ShortcutRow(string Label, KeyChord Keys);
