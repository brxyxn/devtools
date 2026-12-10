using DevTools.Core.Settings;
using DevTools.Core.Shell;
using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Shell;

/// <summary>Which shell overlay is open. Only one at a time.</summary>
public enum ShellOverlay
{
    None,
    Palette,
    Shortcuts,
    Settings,
}

/// <summary>
/// The shell's UI state for one browser tab: theme, sidebar, open overlay, and what the current page told the
/// shell about itself. Components read it and re-render when <see cref="Changed"/> fires.
/// </summary>
// DEV NOTE: registered as a *scoped* service. In Blazor Server a scope lives as long as one browser tab's
// connection (a "circuit"), so every tab gets its own ShellState while singletons are shared by all tabs.
// It is a plain observable store — think a tiny Zustand/Redux store without reducers.
public sealed class ShellState
{
    /// <summary>Key labels to show (set from the request headers when the app starts, see App.razor).</summary>
    public KeyPlatform Platform { get; set; } = KeyPlatform.Windows;

    /// <summary>
    /// The desktop window's keyboard (v1.14.0): browser shortcuts off, <c>Ctrl+N</c> / <c>⌘N</c> for New, its keys
    /// shown in hints. Set by App.razor (see <see cref="DesktopKeyboard.IsOn"/>); false in a browser tab.
    /// </summary>
    public bool DesktopKeyboard { get; set; }

    /// <summary>The keys to show for <paramref name="action"/> in this host (Ctrl+N instead of Alt+N in the desktop window).</summary>
    public KeyChord? KeysFor(ToolAction action) => action.KeysFor(DesktopKeyboard);

    public ThemePreference ThemePreference { get; private set; } = ThemePreference.Dark;

    /// <summary>The theme actually shown: "dark" or "light" (System resolved by the browser).</summary>
    public string ResolvedTheme { get; private set; } = "dark";

    public int EditorFontSize { get; private set; } = 13;

    /// <summary>Wide layout: sidebar shrunk to the icon rail.</summary>
    public bool SidebarCollapsed { get; private set; }

    /// <summary>Narrow layout (≤ 860 px): sidebar drawer open.</summary>
    public bool NavOpen { get; private set; }

    /// <summary>
    /// The window is narrow (≤ 860 px), so the sidebar is a drawer. Reported by shell.js (a matchMedia listener);
    /// false while prerendering, because the server cannot know the window size.
    /// </summary>
    public bool Narrow { get; private set; }

    public ShellOverlay Overlay { get; private set; }

    /// <summary>Settings section to scroll to when the drawer opens ("ai", "updates", …), or null for the top.</summary>
    public string? SettingsSection { get; private set; }

    public PageInfo Page { get; private set; } = PageInfo.Empty;

    // DEV NOTE: `event Action` is C#'s built-in observer list: `+=` subscribes, `-=` unsubscribes, `?.Invoke()`
    // notifies everyone (TS: an EventEmitter with one event). Subscribers must unsubscribe when disposed or the
    // store keeps them alive — the same leak as a forgotten removeEventListener.
    public event Action? Changed;

    public void Open(ShellOverlay overlay, string? settingsSection = null)
    {
        Overlay = overlay;
        SettingsSection = settingsSection;
        NavOpen = false;
        Notify();
    }

    public void CloseAll()
    {
        if (Overlay == ShellOverlay.None && !NavOpen)
        {
            return;
        }

        Overlay = ShellOverlay.None;
        SettingsSection = null;
        NavOpen = false;
        Notify();
    }

    public void SetNavOpen(bool open)
    {
        NavOpen = open;
        Notify();
    }

    public void SetNarrow(bool narrow)
    {
        if (Narrow == narrow)
        {
            return;
        }

        Narrow = narrow;
        Notify();
    }

    public void SetSidebarCollapsed(bool collapsed)
    {
        SidebarCollapsed = collapsed;
        Notify();
    }

    public void SetTheme(ThemePreference preference, string resolved)
    {
        ThemePreference = preference;
        ResolvedTheme = resolved;
        Notify();
    }

    public void SetEditorFontSize(int size)
    {
        EditorFontSize = size;
        Notify();
    }

    /// <summary>Called by <see cref="ShellPage"/>. The owner token stops a page that is being disposed from clearing its successor.</summary>
    public void SetPage(object owner, PageInfo page)
    {
        _pageOwner = owner;
        Page = page;
        Notify();
    }

    public void ClearPage(object owner)
    {
        if (ReferenceEquals(_pageOwner, owner))
        {
            _pageOwner = null;
            Page = PageInfo.Empty;
            Notify();
        }
    }

    private object? _pageOwner;

    private void Notify() => Changed?.Invoke();
}

/// <summary>What the current page tells the shell: header text, palette actions, extra shortcut help.</summary>
/// <param name="Title">Top-bar title and browser tab title.</param>
/// <param name="Description">Top-bar subtitle.</param>
/// <param name="Actions">Palette entries (and key bindings) while this page is open, with their handlers.</param>
/// <param name="Shortcuts">Extra groups for the shortcut help.</param>
/// <param name="HasEditor">Show the code-editor keymap in the shortcut help.</param>
public sealed record PageInfo(
    string Title,
    string? Description,
    IReadOnlyList<PageAction> Actions,
    IReadOnlyList<ShortcutGroup> Shortcuts,
    bool HasEditor)
{
    public static PageInfo Empty { get; } = new("DevTools", null, [], [], false);

    /// <summary>
    /// Same content, comparing the lists item by item. The compiler-generated record equality (==) would compare
    /// the lists by reference, so a page that builds a new but identical list each render would look "changed".
    /// </summary>
    public bool SameAs(PageInfo other) =>
        Title == other.Title
        && Description == other.Description
        && HasEditor == other.HasEditor
        && Actions.SequenceEqual(other.Actions)
        && Shortcuts.Count == other.Shortcuts.Count
        && Shortcuts.Zip(other.Shortcuts).All(p => p.First.Title == p.Second.Title && p.First.Rows.SequenceEqual(p.Second.Rows));
}

/// <summary>A page command plus the code that runs it.</summary>
/// <param name="Action">What the palette, shortcut help and key bindings show.</param>
/// <param name="Run">Create it with <c>EventCallback.Factory.Create(this, Handler)</c> inside the page component.</param>
// DEV NOTE: EventCallback (not a plain Func<Task>) because the action can be started by the shell — a
// shortcut or the palette — rather than by a click inside the page. An EventCallback remembers which component
// created it and re-renders that component after the handler finishes, as if the page had handled the event.
public sealed record PageAction(ToolAction Action, EventCallback Run);
