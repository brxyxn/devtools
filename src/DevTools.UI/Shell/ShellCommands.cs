using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.Core.Updates;
using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Shell;

/// <summary>
/// Runs shell commands by id — from the keyboard, the palette or a button — and builds the key bindings from
/// the same lists, so whatever is shown as a shortcut is exactly what is bound.
/// </summary>
public sealed class ShellCommands(
    ShellState state,
    ToolRegistry registry,
    ISettingsStore settings,
    ShellInterop js,
    ToastService toasts,
    IUpdateService updates,
    NavigationManager navigation)
{
    /// <summary>Id of the toast Undo binding (Mod+Z while an undoable toast is visible).</summary>
    public const string ToastUndo = "toast-undo";

    /// <summary>Reads the saved shell settings into <see cref="ShellState"/>. Runs on every page load, before the first render.</summary>
    public async Task LoadAsync()
    {
        var theme = await settings.GetAsync(SettingKeys.Theme, ThemePreference.Dark);
        state.SetTheme(theme, theme == ThemePreference.Light ? "light" : "dark"); // System is resolved by the browser in InitAsync.
        state.SetSidebarCollapsed(await settings.GetAsync(SettingKeys.SidebarCollapsed, false));
        state.SetEditorFontSize(await settings.GetAsync(SettingKeys.EditorFontSize, 13));
    }

    /// <summary>Runs a global action, a tool jump (<c>jump:&lt;id&gt;</c>) or an action of the current page.</summary>
    public async Task RunAsync(string id)
    {
        // DEV NOTE: a `switch` statement on strings — like Go's switch, each case ends the branch (`break`,
        // `return`). `case var x when cond` would add a guard, similar to TS narrowing.
        switch (id)
        {
            case GlobalActions.Palette:
                // The palette shortcut toggles: pressing Mod+K again closes it.
                if (state.Overlay == ShellOverlay.Palette)
                {
                    state.CloseAll();
                }
                else
                {
                    state.Open(ShellOverlay.Palette);
                }

                return;
            case GlobalActions.Theme:
                await ToggleThemeAsync();
                return;
            case GlobalActions.Settings:
                state.Open(ShellOverlay.Settings);
                return;
            case GlobalActions.AiSettings:
                state.Open(ShellOverlay.Settings, "ai");
                return;
            case GlobalActions.VoiceSettings:
                state.Open(ShellOverlay.Settings, "voice");
                return;
            case GlobalActions.Updates:
                state.Open(ShellOverlay.Settings, "updates");
                // Not awaited: the drawer shows the progress, and a failed check ends up in its status line.
                _ = updates.CheckAsync();
                return;
            case GlobalActions.Shortcuts:
                state.Open(ShellOverlay.Shortcuts);
                return;
            case GlobalActions.Sidebar:
                await ToggleSidebarAsync();
                return;
            case ToastUndo:
                if (toasts.LatestUndoable is { } toast)
                {
                    await toasts.UndoAsync(toast.Id);
                }

                return;
        }

        if (id.StartsWith(GlobalActions.JumpPrefix, StringComparison.Ordinal))
        {
            var tool = registry.Tools.FirstOrDefault(t => t.Id == id[GlobalActions.JumpPrefix.Length..]);
            if (tool is not null)
            {
                state.CloseAll();
                navigation.NavigateTo(tool.Route);
            }

            return;
        }

        var pageAction = state.Page.Actions.FirstOrDefault(a => a.Action.Id == id);
        if (pageAction is not null)
        {
            state.CloseAll();
            await pageAction.Run.InvokeAsync();
        }
    }

    /// <summary>Every binding for the current page: global actions, Alt+digit jumps, page actions, toast Undo.</summary>
    public IReadOnlyList<KeyBinding> Bindings()
    {
        var platform = state.Platform;
        var bindings = new List<KeyBinding>();

        foreach (var action in GlobalActions.All.Where(a => a.Keys is not null))
        {
            bindings.AddRange(action.Keys!.Combos(platform).Select(c => new KeyBinding(c, action.Id, Global: true, KeyChord.SafeInTextFields(c))));
        }

        foreach (var tool in registry.Tools)
        {
            var keys = registry.JumpKeys(tool);
            if (keys is null)
            {
                break;
            }

            bindings.AddRange(keys.Combos(platform).Select(c => new KeyBinding(c, GlobalActions.JumpPrefix + tool.Id, Global: true, InTextFields: true)));
        }

        // In the desktop window an action may have a second shortcut (Ctrl+N for New, v1.14.0): both are bound.
        foreach (var (action, _) in state.Page.Actions)
        {
            foreach (var keys in action.BoundKeys(state.DesktopKeyboard))
            {
                bindings.AddRange(keys.Combos(platform).Select(c => new KeyBinding(c, action.Id, Global: false, action.InTextFields || KeyChord.SafeInTextFields(c))));
            }
        }

        if (toasts.LatestUndoable is not null)
        {
            // Not in text fields: there Mod+Z must stay the field's own undo.
            bindings.Add(new KeyBinding(KeyChord.Canonical("Mod+Z", platform), ToastUndo, Global: false, InTextFields: false));
        }

        return bindings;
    }

    public async Task SetThemeAsync(ThemePreference preference)
    {
        var resolved = await js.SetThemeAsync(ToJs(preference));
        state.SetTheme(preference, resolved);
        await settings.SetAsync(SettingKeys.Theme, preference);
    }

    /// <summary>Flips between dark and light based on what is shown now (so from System it goes to the opposite of the OS theme).</summary>
    public Task ToggleThemeAsync() =>
        SetThemeAsync(state.ResolvedTheme == "dark" ? ThemePreference.Light : ThemePreference.Dark);

    /// <summary>Wide window: collapse to the rail (remembered). Narrow window: open or close the drawer.</summary>
    public async Task ToggleSidebarAsync()
    {
        if (await js.IsNarrowAsync())
        {
            state.SetNavOpen(!state.NavOpen);
            return;
        }

        state.SetSidebarCollapsed(!state.SidebarCollapsed);
        await settings.SetAsync(SettingKeys.SidebarCollapsed, state.SidebarCollapsed);
    }

    public async Task SetEditorFontSizeAsync(int size)
    {
        state.SetEditorFontSize(size);
        await settings.SetAsync(SettingKeys.EditorFontSize, size);
    }

    public static string ToJs(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => "light",
        ThemePreference.System => "system",
        _ => "dark",
    };
}
