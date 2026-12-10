using DevTools.Core.Shell;
using Microsoft.JSInterop;

namespace DevTools.UI.Shell;

/// <summary>A key binding sent to <c>shell.js</c>: when <see cref="Combo"/> is pressed, it calls back with <see cref="Id"/>.</summary>
/// <param name="Combo">Canonical combination (<see cref="KeyChord.Canonical"/>), e.g. "Mod+Shift+L".</param>
/// <param name="Id">Action id passed back to .NET.</param>
/// <param name="Global">Global bindings work while a dialog is open; page bindings do not.</param>
/// <param name="InTextFields">Fire while focus is in an input, textarea or editor.</param>
public sealed record KeyBinding(string Combo, string Id, bool Global, bool InTextFields);

/// <summary>
/// The only place that talks to <c>wwwroot/js/shell.js</c> (keyboard listener, theme, scrolling). Everything
/// here runs in the browser, so it can only be called after the first interactive render.
/// </summary>
// DEV NOTE: IAsyncDisposable is the async version of Go's `defer x.Close()`: the DI container calls
// DisposeAsync when the tab's scope ends, and we release the JS module there.
public sealed class ShellInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/shell.js";
    private Task<IJSObjectReference>? _module;

    // DEV NOTE: `??=` assigns only when null (same as TS). Caching the Task (not the result) means concurrent
    // callers share one import() instead of racing to start two.
    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>
    /// Starts the key listener and applies the theme. Returns the resolved theme ("dark"/"light").
    /// With <paramref name="desktopKeyboard"/> it also cancels the browser's own shortcuts (v1.14.0, the desktop
    /// window); <paramref name="allowDevTools"/> keeps F12 / Ctrl+Shift+I for Development builds.
    /// </summary>
    public async Task<string> InitAsync<T>(DotNetObjectReference<T> callbacks, KeyPlatform platform, string themePreference, IReadOnlyList<KeyBinding> bindings,
        bool desktopKeyboard = false, bool allowDevTools = false)
        where T : class
    {
        var module = await Module;
        return await module.InvokeAsync<string>("init", callbacks, new
        {
            platform = platform == KeyPlatform.Mac ? "mac" : "win",
            themePreference,
            bindings,
            desktopKeyboard,
            allowDevTools,
        });
    }

    public async Task SetBindingsAsync(IReadOnlyList<KeyBinding> bindings) =>
        await (await Module).InvokeVoidAsync("setBindings", bindings);

    /// <summary>Applies "dark", "light" or "system" to &lt;html data-theme&gt;; returns what is now shown.</summary>
    public async Task<string> SetThemeAsync(string preference) =>
        await (await Module).InvokeAsync<string>("setTheme", preference);

    /// <summary>True when the window is narrow enough that the sidebar is a drawer (≤ 860 px).</summary>
    public async Task<bool> IsNarrowAsync() =>
        await (await Module).InvokeAsync<bool>("isNarrow");

    /// <summary>Focuses an element by id (without scrolling it into view).</summary>
    public async Task FocusAsync(string elementId) =>
        await (await Module).InvokeVoidAsync("focusById", elementId);

    public async Task ScrollIntoViewAsync(string elementId) =>
        await (await Module).InvokeVoidAsync("scrollToId", elementId);

    public async ValueTask DisposeAsync()
    {
        if (_module is null)
        {
            return;
        }

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("dispose");
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The tab is already gone (closed or reloaded); there is nothing left to clean up in the browser.
        }
    }
}
