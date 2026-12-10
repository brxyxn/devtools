using System.Diagnostics;
using System.Text;
using DevTools.Core.Diff;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.DiffViewer;

/// <summary>
/// The Diff Viewer page: two editable Monaco editors compared by DevTools.Core (TextDiff, JsonDiff, UnifiedPatch),
/// with change navigation, apply-to-other-side, ignore options and a JSON-aware mode. Layout in DiffViewerPage.razor;
/// everything it does is here.
/// </summary>
public sealed partial class DiffViewerPage : IAsyncDisposable
{
    public const string ToolId = "diff";
    public const string UntitledLeft = "left.txt";
    public const string UntitledRight = "right.txt";

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private DiffInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private DiffEditor? _editor;
    private DotNetObjectReference<DiffCallbacks>? _callbacks;

    // ---- the two sides ----------------------------------------------------------------------------------------

    private readonly Side _l = new(UntitledLeft);
    private readonly Side _r = new(UntitledRight);

    private DiffViewOptions _options = new();
    private bool _restored;
    private bool _loaded;
    private (bool Left, bool Right) _notSaved;
    private DiffCursor? _cursor;

    // ---- the diff ---------------------------------------------------------------------------------------------

    private DiffResult? _result;
    private JsonDiffResult? _json;
    private TimeSpan _elapsed;
    private int _current = -1;

    // The texts and options the latest computation is for, and its task (shared by the page and the editor's requests).
    private (string Left, string Right, DiffViewOptions Options)? _computedFor;
    private Task<DiffResult?>? _computing;
    private CancellationTokenSource? _computeCts;
    private CancellationTokenSource? _save;

    private bool IsEmpty => _l.Text.Length == 0 && _r.Text.Length == 0;

    private int ChangeCount => _result?.Blocks.Count ?? 0;

    /// <summary>Either side is over 5 MB: collapse is forced on and a warning shows.</summary>
    private bool IsLarge => _l.Bytes > DiffLimits.ResponsiveBytes || _r.Bytes > DiffLimits.ResponsiveBytes;

    private JsonDiffResult.Invalid? InvalidJson => _options.JsonMode ? _json as JsonDiffResult.Invalid : null;

    private JsonDiffResult.Ok? Semantic => _options.JsonMode ? _json as JsonDiffResult.Ok : null;

    private KeyPlatform Platform => Shell.Platform;

    /// <summary>One side: its text, file name, and what it was loaded or normalised as (for "edited").</summary>
    // DEV NOTE: a nested class keeps the two sides' bookkeeping in one shape, like a Go struct used twice. Being a
    // class (reference type), `var s = side == Left ? _l : _r;` gives the same object, not a copy.
    private sealed class Side(string untitled)
    {
        public string Untitled { get; } = untitled;
        public string Text { get; set; } = "";
        public string Name { get; set; } = untitled;

        /// <summary>The text as it was loaded (file, paste, sample, restore); differing from it shows "edited".</summary>
        public string Loaded { get; set; } = "";

        /// <summary>JSON-aware mode: the text before it was normalised, and the normalised text the editor got.</summary>
        public string? Raw { get; set; }

        public string? Normalized { get; set; }

        public long Bytes { get; private set; }

        public bool Edited => Text.Length > 0 && !ReferenceEquals(Text, Loaded) && Text != Loaded && Text != Normalized;

        /// <summary>What to save and to show again outside JSON mode: the original when the side is still the normalised text.</summary>
        public string Source => Normalized is not null && Text == Normalized ? Raw ?? Text : Text;

        public void Set(string text)
        {
            Text = text;
            Bytes = Encoding.UTF8.GetByteCount(text);
        }

        public void Load(string text, string? name)
        {
            Set(text);
            Loaded = text;
            Name = string.IsNullOrEmpty(name) ? Untitled : name;
            Raw = Normalized = null;
        }

        public (string Text, string Name, string Loaded, string? Raw, string? Normalized) Capture() => (Text, Name, Loaded, Raw, Normalized);

        public void Restore((string Text, string Name, string Loaded, string? Raw, string? Normalized) s)
        {
            Set(s.Text);
            (Name, Loaded, Raw, Normalized) = (s.Name, s.Loaded, s.Raw, s.Normalized);
        }
    }

    private Side Of(DiffSide side) => side == DiffSide.Left ? _l : _r;

    // ---- lifecycle --------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        _options = await State.GetAsync<DiffViewOptions>(ToolId, "options") ?? new DiffViewOptions();
        var left = await State.GetAsync<string>(ToolId, "left") ?? "";
        var right = await State.GetAsync<string>(ToolId, "right") ?? "";
        if (left.Length > 0 || right.Length > 0)
        {
            _l.Load(left, await State.GetAsync<string>(ToolId, "leftName"));
            _r.Load(right, await State.GetAsync<string>(ToolId, "rightName"));
            _restored = true;
            if (_options.JsonMode)
            {
                await NormalizeAsync();
            }

            await EnsureDiffAsync();
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new DiffCallbacks(OnFileLoadedAsync, OnFileRejectedAsync));
            await Js.InitAsync(_callbacks);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _computeCts?.Cancel();
        _computeCts?.Dispose();
        // Save at once what is still waiting for the 500 ms debounce, so switching tools loses nothing.
        if (_save is not null)
        {
            _save.Cancel();
            _save.Dispose();
            await SaveAsync();
        }

        try
        {
            await Js.DetachAsync();
        }
        catch (JSDisconnectedException)
        {
            // The tab closed.
        }

        _callbacks?.Dispose();
    }

    // ---- actions ----------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            DiffViewerTool.NextChange => () => MoveAsync(+1),
            DiffViewerTool.PreviousChange => () => MoveAsync(-1),
            DiffViewerTool.ApplyRight => () => ApplyAsync(toRight: true),
            DiffViewerTool.ApplyLeft => () => ApplyAsync(toRight: false),
            DiffViewerTool.Swap => SwapAsync,
            DiffViewerTool.ToggleJson => () => SetJsonModeAsync(!_options.JsonMode),
            DiffViewerTool.ToggleWhitespace => () => SetOptionsAsync(_options with { IgnoreWhitespace = !_options.IgnoreWhitespace }),
            DiffViewerTool.ToggleCollapse => () => SetOptionsAsync(_options with { Collapse = !_options.Collapse }),
            DiffViewerTool.ToggleInline => () => SetOptionsAsync(_options with { Inline = !_options.Inline }),
            DiffViewerTool.CopyPatch => CopyPatchAsync,
            DiffViewerTool.OpenLeft => () => Js.OpenFileAsync(DiffSide.Left),
            DiffViewerTool.OpenRight => () => Js.OpenFileAsync(DiffSide.Right),
            DiffViewerTool.SwitchSide => () => _editor?.FocusSideAsync("other") ?? Task.CompletedTask,
            DiffViewerTool.LoadSample => LoadSampleAsync,
            DiffViewerTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    // ---- computing the diff -----------------------------------------------------------------------------------

    /// <summary>
    /// The diff of the current texts with the current options, computed off the render thread. Asking again for the
    /// same texts and options returns the same task, so the page and Monaco's own request share one computation.
    /// A newer computation cancels an older one; null means it was cancelled.
    /// </summary>
    private Task<DiffResult?> EnsureDiffAsync()
    {
        var (left, right, options) = (_l.Text, _r.Text, _options);
        if (_computing is not null && _computedFor is { } k && ReferenceEquals(k.Left, left) && ReferenceEquals(k.Right, right) && k.Options == options)
        {
            return _computing;
        }

        _computeCts?.Cancel();
        _computeCts?.Dispose();
        var cts = _computeCts = new CancellationTokenSource();
        _computedFor = (left, right, options);
        return _computing = ComputeAsync(left, right, options, cts.Token);
    }

    private async Task<DiffResult?> ComputeAsync(string left, string right, DiffViewOptions options, CancellationToken ct)
    {
        (DiffResult Text, JsonDiffResult? Json, TimeSpan Elapsed) computed;
        try
        {
            // DEV NOTE: Task.Run is `go compute(...)` with the result coming back through the await; the circuit keeps
            // rendering and handling keys meanwhile. The token is checked inside the diff's loops.
            computed = await Task.Run(() =>
            {
                var watch = Stopwatch.StartNew();
                var text = TextDiff.Compute(left, right, options.Text, ct);
                var json = options.JsonMode ? JsonDiff.Compute(left, right, options.Json, ct) : null;
                return (text, json, watch.Elapsed);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (ct.IsCancellationRequested)
        {
            return null;
        }

        _result = computed.Text;
        _json = computed.Json;
        _elapsed = computed.Elapsed;
        var count = computed.Text.Blocks.Count;
        _current = count == 0 ? -1 : Math.Clamp(_current, 0, count - 1);
        StateHasChanged();
        return computed.Text;
    }

    /// <summary>Monaco asks for the diff (300 ms after typing stops, or after <see cref="DiffEditor.RefreshDiffAsync"/>).</summary>
    private async Task<DiffAnswer?> ComputeForEditorAsync()
    {
        var result = await EnsureDiffAsync();
        return result is null ? null : new DiffAnswer(result, _current);
    }

    // ---- text changes from the editors ------------------------------------------------------------------------

    private Task OnLeftChangedAsync(string text) => OnSideChangedAsync(_l, text);

    private Task OnRightChangedAsync(string text) => OnSideChangedAsync(_r, text);

    private async Task OnSideChangedAsync(Side side, string text)
    {
        if (text == side.Text)
        {
            return;
        }

        side.Set(text);
        _restored = false;
        ScheduleSave();
        await EnsureDiffAsync();
    }

    private void OnCursorChanged(DiffCursor cursor) => _cursor = cursor;

    /// <summary>Takes edits still inside the editors' debounce, so an action works on what is on screen.</summary>
    private Task FlushAsync() => _editor?.FlushAsync() ?? Task.CompletedTask;

    // ---- loading ----------------------------------------------------------------------------------------------

    private async Task LoadAsync(DiffSide side, string text, string? name)
    {
        Of(side).Load(text, name);
        await AfterLoadAsync();
    }

    private async Task AfterLoadAsync()
    {
        _restored = false;
        if (_options.JsonMode)
        {
            await NormalizeAsync();
        }

        ScheduleSave();
        await EnsureDiffAsync();
    }

    internal async Task LoadSampleAsync()
    {
        _l.Load(DiffSamples.Left, DiffSamples.LeftName);
        _r.Load(DiffSamples.Right, DiffSamples.RightName);
        _current = 0;
        await AfterLoadAsync();
    }

    internal async Task PasteAsync(DiffSide side)
    {
        if (!await Js.ReadClipboardAsync(side))
        {
            Toasts.Show($"The browser blocked clipboard access. Click into the {DiffLabels.Side(side).ToLowerInvariant()} editor and paste with {new KeyChord("Mod+V").ToDisplayString(Platform)} — that needs no permission.",
                icon: "info", duration: TimeSpan.FromSeconds(7));
            return;
        }

        var text = await Js.TakeTextAsync(side);
        await LoadAsync(side, text, null);
    }

    private Task OnFileLoadedAsync(DiffSide side, string name, long size) => InvokeAsync(async () =>
    {
        var text = await Js.TakeTextAsync(side);
        await LoadAsync(side, text, name);
        Toasts.Show($"Opened {name} on the {DiffLabels.Side(side).ToLowerInvariant()}", icon: "file");
        StateHasChanged();
    });

    private Task OnFileRejectedAsync(string message) => InvokeAsync(() =>
    {
        Toasts.Show(message, icon: "alert-circle");
        StateHasChanged();
    });

    // ---- navigation and applying ------------------------------------------------------------------------------

    /// <summary>F7 / Shift+F7: the next or previous change, wrapping around at the ends.</summary>
    internal async Task MoveAsync(int step)
    {
        await FlushAsync();
        var result = await EnsureDiffAsync() ?? _result;
        var count = result?.Blocks.Count ?? 0;
        if (count == 0)
        {
            Toasts.Show(IsEmpty ? "Nothing to compare yet" : "No changes", icon: "info");
            return;
        }

        _current = _current < 0 ? (step > 0 ? 0 : count - 1) : (((_current + step) % count) + count) % count;
        if (_editor is not null)
        {
            await _editor.RevealChangeAsync(_current);
        }
    }

    /// <summary>Ctrl/⌘+Shift+→ / ←: the current change copied over the other side, as one undoable edit there.</summary>
    internal async Task ApplyAsync(bool toRight)
    {
        // The diff of exactly what is on screen, so the lines replaced are the ones the counter points at.
        await FlushAsync();
        var result = await EnsureDiffAsync();
        if (result is null || _current < 0 || _current >= result.Blocks.Count)
        {
            Toasts.Show("No change to apply", icon: "info");
            return;
        }

        if (_editor is not null && await _editor.ApplyChangeAsync(result, _current, toRight))
        {
            OnApplied((_current, toRight));
        }
    }

    // The gutter's » / « (applied in the browser already) and the shortcut both end here.
    private void OnApplied((int Index, bool ToRight) applied) =>
        Toasts.Show($"Applied change {applied.Index + 1} to the {(applied.ToRight ? "right" : "left")} side · {new KeyChord("Mod+Z").ToDisplayString(Platform)} there undoes it",
            icon: applied.ToRight ? "arrow-right" : "chevron-left");

    internal async Task JumpToAsync(JsonChange change)
    {
        if (_editor is not null)
        {
            await _editor.RevealLinesAsync(change.LeftLine, change.RightLine);
        }
    }

    // ---- toolbar ----------------------------------------------------------------------------------------------

    internal async Task SetOptionsAsync(DiffViewOptions options)
    {
        if (options == _options)
        {
            return;
        }

        var reNormalize = _options.JsonMode && options.JsonMode && options.Json != _options.Json;
        var ignoreChanged = options.Text != _options.Text || options.Json != _options.Json || options.JsonMode != _options.JsonMode;
        _options = options;
        ScheduleSave();
        if (reNormalize)
        {
            await FlushAsync();
            await NormalizeAsync();
        }

        if (ignoreChanged)
        {
            await EnsureDiffAsync();
            if (_editor is not null)
            {
                await _editor.RefreshDiffAsync();
            }
        }
    }

    /// <summary>
    /// JSON-aware on: both sides are shown normalised (keys sorted when Ignore key order is on, 2-space indent), and the
    /// Semantic changes panel lists what changed by path. Off: a side not edited since gets its original text back.
    /// </summary>
    internal async Task SetJsonModeAsync(bool on)
    {
        if (on == _options.JsonMode)
        {
            return;
        }

        await FlushAsync();
        if (!on)
        {
            foreach (var side in new[] { _l, _r })
            {
                if (side.Normalized is not null && side.Text == side.Normalized && side.Raw is not null)
                {
                    side.Set(side.Raw);
                }

                side.Raw = side.Normalized = null;
            }
        }

        _options = _options with { JsonMode = on };
        if (on)
        {
            await NormalizeAsync();
        }

        ScheduleSave();
        await EnsureDiffAsync();
        if (_editor is not null)
        {
            await _editor.RefreshDiffAsync();
        }
    }

    // Replaces both sides with their normalised JSON when both parse; otherwise leaves them (the callout explains).
    private async Task NormalizeAsync()
    {
        var (left, right, options) = (_l.Source, _r.Source, _options.Json);
        if (left.Length == 0 && right.Length == 0)
        {
            return;
        }

        var json = await Task.Run(() => JsonDiff.Compute(left, right, options));
        if (json is not JsonDiffResult.Ok ok)
        {
            return;
        }

        (_l.Raw, _l.Normalized) = (left, ok.LeftNormalized);
        (_r.Raw, _r.Normalized) = (right, ok.RightNormalized);
        _l.Set(ok.LeftNormalized);
        _r.Set(ok.RightNormalized);
    }

    internal async Task SwapAsync()
    {
        await FlushAsync();
        Swap();
        await EnsureDiffAsync();
        Toasts.Show("Swapped sides", icon: "swap", undo: async () =>
        {
            Swap();
            await EnsureDiffAsync();
            StateHasChanged();
        });
    }

    private void Swap()
    {
        var left = _l.Capture();
        _l.Restore(_r.Capture());
        _r.Restore(left);
        (_l.Name, _r.Name) = (_l.Name == UntitledRight ? UntitledLeft : _l.Name, _r.Name == UntitledLeft ? UntitledRight : _r.Name);
        ScheduleSave();
    }

    internal async Task ClearAsync()
    {
        await FlushAsync();
        if (IsEmpty)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (left, right) = (_l.Capture(), _r.Capture());
        _l.Load("", null);
        _r.Load("", null);
        _restored = false;
        ScheduleSave();
        await EnsureDiffAsync();
        Toasts.Show("Cleared both sides", icon: "trash", undo: async () =>
        {
            _l.Restore(left);
            _r.Restore(right);
            ScheduleSave();
            await EnsureDiffAsync();
            StateHasChanged();
        });
    }

    /// <summary>A unified diff with 3 lines of context of the texts as they are (no ignore options), for <c>git apply</c>.</summary>
    internal async Task CopyPatchAsync()
    {
        await FlushAsync();
        var (left, right, leftName, rightName) = (_l.Text, _r.Text, _l.Name, _r.Name);
        var patch = await Task.Run(() => UnifiedPatch.Format(TextDiff.Compute(left, right, DiffOptions.Exact), leftName, rightName));
        if (patch.Length == 0)
        {
            Toasts.Show("The sides are identical — no patch to copy", icon: "info");
            return;
        }

        if (await Js.CopyAsync(patch))
        {
            Toasts.Show(DiffLabels.PatchCopied(patch), icon: "copy");
        }
        else
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
        }
    }

    internal void OpenShortcuts() => Shell.Open(ShellOverlay.Shortcuts);

    // ---- view helpers -----------------------------------------------------------------------------------------

    private IReadOnlyList<EditorMarker> MarkersFor(DiffSide side) =>
        InvalidJson is { } invalid && invalid.Side == side && invalid.Error.Code != "empty"
            ? [new EditorMarker(invalid.Error.At.Line, invalid.Error.At.Column,
                invalid.Error.Hint is null ? invalid.Error.Message : $"{invalid.Error.Message}\n{invalid.Error.Hint}", MarkerSeverity.Error,
                EndColumn: invalid.Error.At.Column + Math.Max(1, invalid.Error.Length), Inline: invalid.Error.Message)]
            : [];

    private string SideInfo(DiffSide side)
    {
        var text = _result is { } r && ReferenceEquals((side == DiffSide.Left ? r.Left : r.Right).Text, Of(side).Text)
            ? (side == DiffSide.Left ? r.Left : r.Right)
            : new DiffText(Of(side).Text);
        return DiffLabels.SideInfo(text);
    }

    /// <summary>Syntax highlighting from the file names (left first), else from the content.</summary>
    private string Language => LanguageFor(_l.Name) ?? LanguageFor(_r.Name) ?? (_options.JsonMode || LooksLikeJson(_l.Text) || LooksLikeJson(_r.Text) ? "json" : "plaintext");

    internal static string? LanguageFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".json" or ".jsonc" => "json",
        ".cs" or ".csx" => "csharp",
        ".js" or ".mjs" or ".cjs" => "javascript",
        ".ts" or ".tsx" => "typescript",
        ".go" => "go",
        ".py" => "python",
        ".yaml" or ".yml" => "yaml",
        ".xml" or ".csproj" or ".props" or ".targets" or ".config" or ".resx" => "xml",
        ".html" or ".htm" or ".razor" or ".cshtml" => "html",
        ".css" => "css",
        ".scss" => "scss",
        ".sql" => "sql",
        ".md" => "markdown",
        ".sh" or ".bash" => "shell",
        ".ps1" or ".psm1" => "powershell",
        ".java" => "java",
        ".rs" => "rust",
        ".dockerfile" => "dockerfile",
        _ => Path.GetFileName(name).Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) ? "dockerfile" : null,
    };

    private static bool LooksLikeJson(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '{' or '[';
    }

    // ---- persistence ------------------------------------------------------------------------------------------

    // Saved 500 ms after the last change; a newer change restarts the wait.
    private void ScheduleSave()
    {
        _save?.Cancel();
        _save?.Dispose();
        var cts = _save = new CancellationTokenSource();
        _ = InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(_saveDelay, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await SaveAsync();
            if (ReferenceEquals(_save, cts))
            {
                _save = null;
            }

            // Nothing on screen depends on the save except "Not saved", but bUnit's WaitForAssertion only re-checks after a render.
            StateHasChanged();
        });
    }

    private async Task SaveAsync()
    {
        _notSaved = (!await SaveSideAsync("left", _l.Source), !await SaveSideAsync("right", _r.Source));
        await State.SetAsync(ToolId, "leftName", _l.Name);
        await State.SetAsync(ToolId, "rightName", _r.Name);
        await State.SetAsync(ToolId, "options", _options);
    }

    // A side over 10 MB is not kept (the store refuses it); its old value is removed so a restart does not bring back stale text.
    private async Task<bool> SaveSideAsync(string key, string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= IToolStateStore.MaxValueBytes && await State.SetAsync(ToolId, key, text))
        {
            return true;
        }

        await State.DeleteAsync(ToolId, key);
        return false;
    }
}
