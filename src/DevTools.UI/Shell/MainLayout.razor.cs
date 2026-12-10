using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace DevTools.UI.Shell;

// DEV NOTE: `partial` lets one class be split over several files; the Razor compiler generates the other half
// from MainLayout.razor. Same idea as Go spreading one package's methods over several files.
public sealed partial class MainLayout : IDisposable
{
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private ShellCommands Commands { get; set; } = default!;
    [Inject] private ShellInterop Js { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IHostEnvironment Environment { get; set; } = default!;
    [Inject] private ILogger<MainLayout> Log { get; set; } = default!;

    // DEV NOTE: DotNetObjectReference wraps this component so JavaScript can call its [JSInvokable] methods
    // (shell.js does `callbacks.invokeMethodAsync('OnShortcut', id)`). It must be disposed, or the
    // component stays reachable from JS forever.
    private DotNetObjectReference<MainLayout>? _callbacks;
    private IReadOnlyList<KeyBinding> _sentBindings = [];
    private bool _jsReady;

    // For giving focus back to the top bar toggle when the narrow drawer closes (see OnAfterRenderAsync).
    private bool _navWasOpen;
    private bool _navClosedByNavigation;

    protected override async Task OnInitializedAsync()
    {
        // Runs twice per page load: once while prerendering the HTML on the server, once when the interactive
        // connection starts. Both read the same settings, so the first paint already has the right sidebar.
        await Commands.LoadAsync();
        Shell.Changed += OnStateChanged;
        Toasts.Changed += OnStateChanged;
        Navigation.LocationChanged += OnLocationChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // DEV NOTE: OnAfterRender is useEffect: it runs after the DOM is updated. JS interop is only possible
        // here (or later), never during prerendering, because there is no browser connection yet.
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(this);
            _sentBindings = Commands.Bindings();
            // Development builds keep the WebView's DevTools keys (F12, Ctrl+Shift+I), as Program.cs keeps DevTools on.
            var resolved = await Js.InitAsync(_callbacks, Shell.Platform, ShellCommands.ToJs(Shell.ThemePreference), _sentBindings,
                Shell.DesktopKeyboard, allowDevTools: Environment.IsDevelopment());
            _jsReady = true;
            Shell.SetTheme(Shell.ThemePreference, resolved);
            Shell.SetNarrow(await Js.IsNarrowAsync());
            return;
        }

        // The drawer just closed (×, Esc, the scrim or the toggle): focus goes back to the toggle, which is where a
        // keyboard user opened it. Not after following a link (the new page's <h1> takes focus, see Routes.razor) and
        // not when Settings or the palette opened from the drawer (they manage their own focus).
        if (_navWasOpen && !Shell.NavOpen && !_navClosedByNavigation && Shell.Overlay == ShellOverlay.None && _jsReady)
        {
            await Js.FocusAsync("sidebar-toggle");
        }

        _navWasOpen = Shell.NavOpen;
        _navClosedByNavigation = false;

        // The page or the toasts may have changed which keys are bound; send the new list only when it differs.
        var bindings = Commands.Bindings();
        if (_jsReady && !bindings.SequenceEqual(_sentBindings))
        {
            _sentBindings = bindings;
            await Js.SetBindingsAsync(bindings);
        }
    }

    [JSInvokable]
    public Task OnShortcut(string id)
    {
        // Debug only: the browser tests read it to tell "the key never reached .NET" from "the action failed".
        Log.LogDebug("Shortcut {Id}", id);
        return Commands.RunAsync(id);
    }

    [JSInvokable]
    public void OnEscape() => Shell.CloseAll();

    [JSInvokable]
    public void OnNarrowChanged(bool narrow) => Shell.SetNarrow(narrow);

    [JSInvokable]
    public void OnResolvedThemeChanged(string resolved) => Shell.SetTheme(Shell.ThemePreference, resolved);

    private void OnStateChanged() => _ = InvokeAsync(StateHasChanged);

    // Following a link from the narrow-layout drawer closes it.
    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        if (Shell.NavOpen)
        {
            _navClosedByNavigation = true;
            Shell.SetNavOpen(false);
        }
    }

    public void Dispose()
    {
        Shell.Changed -= OnStateChanged;
        Toasts.Changed -= OnStateChanged;
        Navigation.LocationChanged -= OnLocationChanged;
        _callbacks?.Dispose();
    }
}
