using System.Text;
using DevTools.Core.JsonNormalizer;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonNormalizer;

/// <summary>
/// The JSON Normalizer page: an editable input on the left, the same JSON with renamed keys on the right (read-only),
/// a collision callout above and the rename summary below. Output is recomputed 150 ms after typing stops and at once
/// on any option change; while the input does not parse, the last valid output stays, dimmed. Layout in
/// JsonNormalizerPage.razor; everything it does is here.
/// </summary>
public sealed partial class JsonNormalizerPage : IAsyncDisposable
{
    public const string ToolId = "json-normalizer";
    public const string UntitledName = "untitled.json";

    /// <summary>Pause after the last keystroke before normalizing.</summary>
    public const int DebounceMs = 150;

    /// <summary>Above this size the output waits for a 1 s pause in typing instead of 150 ms.</summary>
    public const long LiveLimitBytes = 10L * 1024 * 1024;

    /// <summary>Largest input normalized at all.</summary>
    public const long MaxInputBytes = NormalizerInterop.MaxFileBytes;

    /// <summary>Most renamed keys underlined in the output; past this the legend says they are not highlighted.</summary>
    public const int MaxHighlights = 20_000;

    private static readonly TimeSpan _largeExtraDelay = TimeSpan.FromMilliseconds(1000 - DebounceMs);
    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;
    [Inject] private NormalizerInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private CodeEditor? _outputEditor;
    private DotNetObjectReference<NormalizerCallbacks>? _callbacks;

    // ---- state ----------------------------------------------------------------------------------------------

    private string _text = "";
    private string _fileName = UntitledName;
    private bool _bom;
    private NormalizeOptions _options = new();

    private NormalizeResult _result = NormalizeResult.Empty; // the latest run
    private string? _resultText; // the input _result was computed from
    private NormalizeResult? _shown; // the run whose output is on screen: the latest one with output
    private string _output = "";
    private long _outputBytes;
    private ICollection<KeyRename> _renameRows = [];
    private IReadOnlyList<EditorMarker> _inputMarkers = [];
    private IReadOnlyList<EditorMarker> _outputMarkers = [];
    private IReadOnlyList<EditorHighlight> _highlights = [];
    private bool _tooManyToHighlight;
    private bool _mixedCase;
    private bool _choicesOpen;
    private (int Line, int Column) _cursor = (1, 1);
    private long _inputBytes;
    private bool _crlf;
    private bool _restored;
    private bool _optionsSaved;
    private bool _tooLargeToSave;
    private bool _largeInput;
    private string? _tooLarge;
    private bool _loaded;
    private long? _pastedBytes; // a toolbar paste waiting for its result, to say how long it took

    private CancellationTokenSource? _run;
    private CancellationTokenSource? _save;

    private bool IsEmpty => string.IsNullOrWhiteSpace(_text);

    private string OutputName => JsonKeyNormalizer.OutputFileName(_fileName, _options.Case);

    private KeyPlatform Platform => Shell.Platform;

    /// <summary>The input does not parse and the output on screen is from before.</summary>
    private bool IsStale => _result.Error is not null && _shown is not null;

    private bool CanCopy => _shown?.Output is not null && !_result.IsStopped && _tooLarge is null;

    private string? NoOutputMessage =>
        _tooLarge is not null ? "No output — the input is over the 50 MB limit."
        : _result.IsStopped ? "No output while collisions exist — pick another collision rule."
        : _result.Error is not null && _shown is null ? "No output yet — fix the input."
        : null;

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        if (await State.GetAsync<NormalizerOptions>(ToolId, "options") is { } saved)
        {
            _options = saved.ToNormalizeOptions();
            _optionsSaved = true;
        }

        if (await State.GetAsync<NormalizerInput>(ToolId, "input") is { Text.Length: > 0 } input)
        {
            (_text, _fileName) = (input.Text, input.FileName);
            _restored = true;
            await RunAsync(live: false);
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new NormalizerCallbacks(OnFileLoadedAsync, OnFileRejectedAsync));
            await Js.InitAsync(_callbacks);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _run?.Cancel();
        _run?.Dispose();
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

    // ---- normalizing ----------------------------------------------------------------------------------------

    // The user replaced the whole text by hand: it is no longer that file.
    private void OnReplaced()
    {
        _fileName = UntitledName;
        _bom = false;
    }

    private void OnCursorChanged((int Line, int Column) position) => _cursor = position;

    private async Task OnTextChangedAsync(string text)
    {
        _text = text;
        _restored = false;
        ScheduleSave();
        await RunAsync(live: true);
    }

    /// <summary>
    /// Normalizes the current text off the render thread. A newer run cancels an older one; only the newest run's
    /// result is shown. <paramref name="live"/> runs come from typing: above 10 MB they wait for a longer pause first.
    /// </summary>
    private async Task RunAsync(bool live)
    {
        _run?.Cancel();
        _run?.Dispose();
        var cts = _run = new CancellationTokenSource();
        var text = _text;
        var options = _options;

        _inputBytes = Encoding.UTF8.GetByteCount(text);
        _crlf = text.Contains("\r\n", StringComparison.Ordinal);
        _largeInput = _inputBytes > LiveLimitBytes;
        _tooLarge = _inputBytes > MaxInputBytes
            ? $"File too large ({NormalizerText.FormatSize(_inputBytes)}). The limit is {MaxInputBytes / 1048576} MB."
            : null;
        if (_tooLarge is not null)
        {
            Show(NormalizeResult.Empty, text);
            return;
        }

        NormalizeResult result;
        try
        {
            if (live && _largeInput)
            {
                StateHasChanged(); // the status bar says why the output waits
                await Task.Delay(_largeExtraDelay, cts.Token);
            }

            // DEV NOTE: Task.Run moves the CPU work to the thread pool (like `go normalize(...)` plus a channel for
            // the result); awaiting it frees the circuit to keep rendering and receiving keystrokes meanwhile.
            result = await Task.Run(() => JsonKeyNormalizer.Normalize(text, options, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(cts, _run))
        {
            return; // a newer run started meanwhile
        }

        Show(result, text);
    }

    private void Show(NormalizeResult result, string text)
    {
        _result = result;
        _resultText = text;
        _inputMarkers = result.Error is { } error
            ? [new EditorMarker(error.At.Line, error.At.Column, error.Hint is null ? error.Message : $"{error.Message}\n{error.Hint}",
                MarkerSeverity.Error, EndColumn: error.At.Column + Math.Max(1, error.Length), Inline: error.Describe())]
            : [];

        if (result.Error is null)
        {
            _mixedCase = result.MixedCase;
            _renameRows = result.Renames as ICollection<KeyRename> ?? result.Renames.ToList();
            if (result.IsEmpty)
            {
                _shown = null;
                SetOutput(null);
            }
            else if (result.Output is not null)
            {
                _shown = result;
                SetOutput(result);
            }
            else
            {
                _choicesOpen = true; // stopped by the Fail rule: the way out is another rule
            }
        }

        if (result.Collisions.Count == 0 && result.Error is null)
        {
            _choicesOpen = false;
        }

        if (_pastedBytes is { } pasted)
        {
            _pastedBytes = null;
            Toasts.Show(result.Error is not null
                ? $"Pasted {NormalizerText.FormatSize(pasted)} — not valid JSON"
                : $"Pasted {NormalizerText.FormatSize(pasted)} — normalized in {FormatDuration(result.Elapsed)}", icon: "clipboard");
        }

        StateHasChanged();
    }

    // The output editor's text, dotted underlines on renamed keys and amber collision lines.
    private void SetOutput(NormalizeResult? result)
    {
        _output = result?.Output ?? "";
        _outputBytes = Encoding.UTF8.GetByteCount(_output);
        if (result is null)
        {
            (_highlights, _outputMarkers, _tooManyToHighlight) = ([], [], false);
            return;
        }

        _tooManyToHighlight = result.Renames.Count > MaxHighlights;
        _highlights = _tooManyToHighlight
            ? []
            : result.Renames.Select(r => new EditorHighlight(r.OutputAt.Line, r.OutputAt.Column,
                r.OutputAt.Column + JsonKeyNormalizer.QuoteKey(r.After).Length, "dt-renamed")).ToList();

        var markers = result.Renames.Where(r => r.IsCollision).Take(MaxHighlights)
            .Select(r => CollisionMarker(r.OutputAt, r.After, $"collision — was \"{r.Before}\"")).ToList();
        if (_options.Collisions == CollisionRule.LeaveUnrenamed)
        {
            markers.AddRange(result.Collisions.Take(MaxHighlights).Select(c =>
                CollisionMarker(c.OutputAt, c.InputKeys[^1], $"collision — left as \"{c.InputKeys[^1]}\"")));
        }

        _outputMarkers = markers;

        static EditorMarker CollisionMarker(Core.Json.TextPosition at, string key, string text) =>
            new(at.Line, at.Column, text, MarkerSeverity.Warning, EndColumn: at.Column + JsonKeyNormalizer.QuoteKey(key).Length, Inline: text);
    }

    // Before Copy or Download: the output must belong to the text as it is now, including what was just typed.
    private async Task EnsureCurrentAsync()
    {
        var text = _editor is null ? _text : await _editor.FlushAsync();
        if (!ReferenceEquals(text, _resultText) && text != _resultText)
        {
            await RunAsync(live: false);
        }
    }

    // ---- options --------------------------------------------------------------------------------------------

    internal Task SetCaseAsync(KeyCase target) => SetOptionsAsync(_options with { Case = target });

    internal Task ToggleRecursiveAsync() => SetOptionsAsync(_options with { Recursive = !_options.Recursive });

    internal Task SetAcronymsAsync(AcronymStyle acronyms) => SetOptionsAsync(_options with { Acronyms = acronyms });

    internal Task ToggleSortAsync()
    {
        Toasts.Show(_options.SortKeys ? "Sort keys off" : "Sort keys on", icon: "sort");
        return SetOptionsAsync(_options with { SortKeys = !_options.SortKeys });
    }

    internal async Task SetCollisionRuleAsync(CollisionRule rule)
    {
        var previous = _options.Collisions;
        if (rule == previous)
        {
            return;
        }

        await SetOptionsAsync(_options with { Collisions = rule });
        Toasts.Show("Collision rule updated — output re-rendered", icon: "check-circle", undo: () => SetOptionsAsync(_options with { Collisions = previous }));
    }

    private async Task SetOptionsAsync(NormalizeOptions options)
    {
        _options = options;
        ScheduleSave();
        if (!IsEmpty)
        {
            await RunAsync(live: false);
        }
        else
        {
            StateHasChanged();
        }
    }

    private void ToggleChoices() => _choicesOpen = !_choicesOpen;

    internal Task ResolveCollisionsAsync()
    {
        if (_result.Collisions.Count == 0)
        {
            Toasts.Show("No key collisions to resolve", icon: "info");
            return Task.CompletedTask;
        }

        _choicesOpen = true;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Task ShowCollisionAsync()
    {
        var at = _result.Collisions.Count > 0 ? _result.Collisions[0].OutputAt : default;
        return at.Line > 0 && _outputEditor is not null ? _outputEditor.RevealLineAsync(at.Line, at.Column) : Task.CompletedTask;
    }

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            JsonNormalizerTool.CasePascal => () => SetCaseAsync(KeyCase.Pascal),
            JsonNormalizerTool.CaseCamel => () => SetCaseAsync(KeyCase.Camel),
            JsonNormalizerTool.CaseSnake => () => SetCaseAsync(KeyCase.Snake),
            JsonNormalizerTool.ToggleSort => ToggleSortAsync,
            JsonNormalizerTool.CopyOutput => CopyOutputAsync,
            JsonNormalizerTool.Download => DownloadAsync,
            JsonNormalizerTool.Swap => SwapAsync,
            JsonNormalizerTool.ResolveCollisions => ResolveCollisionsAsync,
            JsonNormalizerTool.OpenFile => Js.OpenFileAsync,
            JsonNormalizerTool.Paste => PasteAsync,
            JsonNormalizerTool.ReadClipboard => ReadClipboardAsync,
            JsonNormalizerTool.LoadSample => LoadSampleAsync,
            JsonNormalizerTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    internal async Task CopyOutputAsync()
    {
        await EnsureCurrentAsync();
        if (!CanCopy)
        {
            Toasts.Show("No output to copy", icon: "info");
            return;
        }

        if (!await Js.CopyAsync(_output))
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
            return;
        }

        Toasts.Show($"Copied output ({NormalizerText.FormatSize(_outputBytes)})", icon: "copy");
    }

    internal async Task DownloadAsync()
    {
        await EnsureCurrentAsync();
        if (!CanCopy)
        {
            Toasts.Show("No output to download", icon: "info");
            return;
        }

        var name = OutputName;
        // The desktop window asks where to save (when its webview can); a browser tab downloads as usual.
        var outcome = await Js.DownloadAsync(name, _output, preferDialog: App.Channel == AppChannel.Desktop);
        if (outcome != NormalizerSaveOutcome.Cancelled)
        {
            Toasts.Show($"Saved {name}", icon: "download");
        }
    }

    internal async Task CopyMapAsync()
    {
        var renames = _result.Renames;
        if (renames.Count == 0)
        {
            Toasts.Show("No renames to copy", icon: "info");
            return;
        }

        if (!await Js.CopyAsync(JsonKeyNormalizer.RenameMapCsv(renames)))
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
            return;
        }

        Toasts.Show($"Copied rename map as CSV ({renames.Count:N0} {(renames.Count == 1 ? "row" : "rows")})", icon: "copy");
    }

    /// <summary>Output → input: the output replaces the input, with Undo.</summary>
    internal async Task SwapAsync()
    {
        await EnsureCurrentAsync();
        if (!CanCopy)
        {
            Toasts.Show("No output to use as input", icon: "info");
            return;
        }

        var (text, name, bom) = (_editor is null ? _text : await _editor.FlushAsync(), _fileName, _bom);
        await SetInputAsync(_output, OutputName, bom: false);
        Toasts.Show("Output moved to input", icon: "swap", undo: () => SetInputAsync(text, name, bom));
    }

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            ClipboardBlocked();
            return;
        }

        var text = await Js.TakeTextAsync();
        _pastedBytes = Encoding.UTF8.GetByteCount(text);
        if (_editor is not null)
        {
            await _editor.InsertAtCursorAsync(text); // reported back like typing; the result's toast follows
        }
    }

    internal async Task ReadClipboardAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            ClipboardBlocked();
            return;
        }

        await SetInputAsync(await Js.TakeTextAsync(), UntitledName, bom: false);
    }

    private void ClipboardBlocked() =>
        Toasts.Show($"The browser blocked clipboard access. Paste with {new KeyChord("Mod+V").ToDisplayString(Platform)} in the input editor instead — that needs no permission.",
            icon: "info", duration: TimeSpan.FromSeconds(7));

    internal Task LoadSampleAsync() => SetInputAsync(NormalizerSamples.UsersExport, NormalizerSamples.UsersExportFileName, bom: false);

    internal async Task ClearAsync()
    {
        var text = _editor is null ? _text : await _editor.FlushAsync();
        if (text.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (name, bom) = (_fileName, _bom);
        await SetInputAsync("", UntitledName, bom: false);
        Toasts.Show($"Cleared {name} ({NormalizerText.FormatSize(Encoding.UTF8.GetByteCount(text))})", icon: "trash",
            undo: () => SetInputAsync(text, name, bom));
    }

    // A new input from outside the editor (file, clipboard, sample, swap, clear).
    private async Task SetInputAsync(string text, string fileName, bool bom)
    {
        (_text, _fileName, _bom) = (text, fileName, bom);
        _restored = false;
        ScheduleSave();
        await RunAsync(live: false);
    }

    // ---- files ----------------------------------------------------------------------------------------------

    private Task OnFileLoadedAsync(string name, long size, bool bom) => InvokeAsync(async () =>
    {
        await SetInputAsync(await Js.TakeTextAsync(), name, bom);
        Toasts.Show($"Opened {name} ({NormalizerText.FormatSize(size)})", icon: "file");
    });

    private Task OnFileRejectedAsync(string message) => InvokeAsync(() =>
    {
        Toasts.Show(message, icon: "alert-circle");
        StateHasChanged();
    });

    // ---- persistence ----------------------------------------------------------------------------------------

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

            StateHasChanged();
        });
    }

    private async Task SaveAsync()
    {
        // The store refuses values over 10 MB (and drops any older one), so a huge input is simply not restored.
        _tooLargeToSave = !await State.SetAsync(ToolId, "input", new NormalizerInput(_text, _fileName));
        await State.SetAsync(ToolId, "options", NormalizerOptions.From(_options));
        _optionsSaved = true;
    }

    // ---- view helpers ---------------------------------------------------------------------------------------

    // "0.0 ms" reads as "did not run", so anything under 0.1 ms is shown as "<0.1 ms".
    internal static string FormatDuration(TimeSpan t) => t.TotalMilliseconds < 0.1 ? "<0.1 ms"
        : t.TotalMilliseconds < 1
        ? t.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms"
        : Math.Round(t.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";
}
