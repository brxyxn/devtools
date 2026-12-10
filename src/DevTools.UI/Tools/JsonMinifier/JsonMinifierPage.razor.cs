using System.Text;
using DevTools.Core.Json;
using DevTools.Core.JsonMinifier;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonMinifier;

/// <summary>
/// The JSON Minifier page: an editable input on the left, the minified or pretty-printed output on the right
/// (read-only), the size before and after above them. Output is recomputed 150 ms after typing stops and at once on
/// any option change. Layout in JsonMinifierPage.razor; everything it does is here.
/// </summary>
public sealed partial class JsonMinifierPage : IAsyncDisposable
{
    public const string ToolId = "json-minifier";
    public const string UntitledName = "untitled.json";

    /// <summary>Pause after the last keystroke before formatting.</summary>
    public const int DebounceMs = 150;

    /// <summary>Above this size the output waits for a 1 s pause in typing instead of 150 ms.</summary>
    public const long LiveLimitBytes = 10L * 1024 * 1024;

    /// <summary>Largest input formatted at all.</summary>
    public const long MaxInputBytes = MinifierInterop.MaxFileBytes;

    // The editor already waited DebounceMs; large inputs wait this much more, 1 s in all.
    private static readonly TimeSpan _largeExtraDelay = TimeSpan.FromMilliseconds(1000 - DebounceMs);
    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;
    [Inject] private MinifierInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private DotNetObjectReference<MinifierCallbacks>? _callbacks;

    // ---- state ----------------------------------------------------------------------------------------------

    private string _text = "";
    private string _fileName = UntitledName;
    private bool _bom;
    private bool _stripJsonc;
    private JsonLayout _layout = JsonLayout.Minify;
    private IndentStyle _indent = IndentStyle.TwoSpaces;
    private bool _sortKeys;

    private JsonFormatResult _result = JsonFormatResult.Empty;
    private string? _resultText; // the input _result was computed from
    private string _output = "";
    private IReadOnlyList<EditorMarker> _markers = [];
    private (int Line, int Column) _cursor = (1, 1);
    private JsonIndent _inputIndent = JsonIndent.TwoSpaces;
    private long _inputBytes;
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

    private JsonFormatOptions Options => new(_layout, _indent, _sortKeys, _stripJsonc);

    private string OutputName => JsonFormatter.OutputFileName(_fileName, _layout);

    private KeyPlatform Platform => Shell.Platform;

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        if (await State.GetAsync<MinifierOptions>(ToolId, "options") is { } saved)
        {
            var options = saved.ToFormatOptions(stripJsonc: false);
            (_layout, _indent, _sortKeys) = (options.Layout, options.Indent, options.SortKeys);
            _optionsSaved = true;
        }

        if (await State.GetAsync<MinifierInput>(ToolId, "input") is { Text.Length: > 0 } input)
        {
            (_text, _fileName, _stripJsonc) = (input.Text, input.FileName, input.StripJsonc);
            _restored = true;
            await RunAsync(live: false);
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new MinifierCallbacks(OnFileLoadedAsync, OnFileRejectedAsync));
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

    // ---- formatting -----------------------------------------------------------------------------------------

    // The user replaced the whole text by hand: it is no longer that file, so name, BOM and JSONC flag reset.
    private void OnReplaced()
    {
        _fileName = UntitledName;
        _bom = false;
        _stripJsonc = false;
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
    /// Formats the current text off the render thread. A newer run cancels an older one (CancellationToken is .NET's
    /// context.Context); only the newest run's result is shown. <paramref name="live"/> runs come from typing: above
    /// 10 MB they wait for a longer pause first.
    /// </summary>
    private async Task RunAsync(bool live)
    {
        _run?.Cancel();
        _run?.Dispose();
        var cts = _run = new CancellationTokenSource();
        var text = _text;
        var options = Options;

        _inputBytes = Encoding.UTF8.GetByteCount(text);
        _largeInput = _inputBytes > LiveLimitBytes;
        _tooLarge = _inputBytes > MaxInputBytes
            ? $"File too large ({MinifierText.FormatSize(_inputBytes)}). The limit is {MaxInputBytes / 1048576} MB."
            : null;
        if (_tooLarge is not null)
        {
            Show(JsonFormatResult.Empty, text);
            return;
        }

        JsonFormatResult result;
        try
        {
            if (live && _largeInput)
            {
                StateHasChanged(); // the status bar says why the output waits
                await Task.Delay(_largeExtraDelay, cts.Token);
            }

            // DEV NOTE: Task.Run moves the CPU work to the thread pool (like `go format(...)` plus a channel for the
            // result); awaiting it frees the circuit to keep rendering and receiving keystrokes meanwhile.
            result = await Task.Run(() => JsonFormatter.Format(text, options, cts.Token), cts.Token);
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

    private void Show(JsonFormatResult result, string text)
    {
        _result = result;
        _resultText = text;
        _output = result.Output ?? "";
        _inputIndent = JsonFormatter.DetectIndent(text);
        _markers = result.Error is { } error
            ? [new EditorMarker(error.At.Line, error.At.Column, error.Hint is null ? error.Message : $"{error.Message}\n{error.Hint}",
                MarkerSeverity.Error, EndColumn: error.At.Column + Math.Max(1, error.Length), Inline: MinifierText.ErrorInline(error))]
            : [];

        if (_pastedBytes is { } pasted)
        {
            _pastedBytes = null;
            Toasts.Show(result.Output is null
                ? $"Pasted {MinifierText.FormatSize(pasted)} — not valid JSON"
                : $"Pasted {MinifierText.FormatSize(pasted)} — {MinifierText.Verb(_layout)} in {FormatDuration(result.Elapsed)}", icon: "clipboard");
        }

        StateHasChanged();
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

    internal Task SetLayoutAsync(JsonLayout layout)
    {
        _layout = layout;
        return OptionsChangedAsync();
    }

    /// <summary>Picking an indent while minifying switches to pretty-print.</summary>
    internal Task SetIndentAsync(IndentStyle indent)
    {
        (_indent, _layout) = (indent, JsonLayout.Pretty);
        return OptionsChangedAsync();
    }

    internal Task ToggleSortAsync()
    {
        _sortKeys = !_sortKeys;
        Toasts.Show(_sortKeys ? "Sort keys on — output only, input untouched" : "Sort keys off", icon: "sort");
        return OptionsChangedAsync();
    }

    private async Task OptionsChangedAsync()
    {
        ScheduleSave();
        if (!IsEmpty)
        {
            await RunAsync(live: false);
        }
    }

    /// <summary>Turns on the per-input JSONC flag: comments and trailing commas are left out of the output.</summary>
    internal async Task StripJsoncAsync()
    {
        if (_stripJsonc || _result.Jsonc is null || _result.Error is null)
        {
            Toasts.Show(_stripJsonc ? "Comments are already stripped from the output" : "No JSONC comments or trailing commas to strip", icon: "info");
            return;
        }

        _stripJsonc = true;
        ScheduleSave();
        await RunAsync(live: false);
        if (_result.Output is not null && _result.Jsonc is { } jsonc)
        {
            Toasts.Show(MinifierText.StrippedToast(jsonc, _layout), icon: "sparkles", undo: async () =>
            {
                _stripJsonc = false;
                ScheduleSave();
                await RunAsync(live: false);
            });
        }
    }

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            JsonMinifierTool.ModeMinify => () => SetLayoutAsync(JsonLayout.Minify),
            JsonMinifierTool.ModePretty => () => SetLayoutAsync(JsonLayout.Pretty),
            JsonMinifierTool.IndentTwo => () => SetIndentAsync(IndentStyle.TwoSpaces),
            JsonMinifierTool.IndentFour => () => SetIndentAsync(IndentStyle.FourSpaces),
            JsonMinifierTool.IndentTab => () => SetIndentAsync(IndentStyle.Tab),
            JsonMinifierTool.ToggleSort => ToggleSortAsync,
            JsonMinifierTool.CopyOutput => CopyOutputAsync,
            JsonMinifierTool.Download => DownloadAsync,
            JsonMinifierTool.StripJsonc => StripJsoncAsync,
            JsonMinifierTool.OpenFile => Js.OpenFileAsync,
            JsonMinifierTool.Paste => PasteAsync,
            JsonMinifierTool.ReadClipboard => ReadClipboardAsync,
            JsonMinifierTool.LoadSample => LoadSampleAsync,
            JsonMinifierTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    internal async Task CopyOutputAsync()
    {
        await EnsureCurrentAsync();
        if (_result.Output is not { } output)
        {
            Toasts.Show("No output to copy", icon: "info");
            return;
        }

        if (!await Js.CopyAsync(output))
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
            return;
        }

        Toasts.Show($"Copied output ({MinifierText.FormatSize(_result.Sizes!.OutputBytes)})", icon: "copy");
    }

    internal async Task DownloadAsync()
    {
        await EnsureCurrentAsync();
        if (_result.Output is not { } output)
        {
            Toasts.Show("No output to download", icon: "info");
            return;
        }

        var name = OutputName;
        // The desktop window asks where to save (when its webview can); a browser tab downloads as usual.
        var outcome = await Js.DownloadAsync(name, output, preferDialog: App.Channel == AppChannel.Desktop);
        if (outcome != SaveOutcome.Cancelled)
        {
            Toasts.Show($"Saved {name}", icon: "download");
        }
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

    internal Task LoadSampleAsync() => SetInputAsync(MinifierSamples.Order, MinifierSamples.OrderFileName, bom: false);

    internal async Task ClearAsync()
    {
        var text = _editor is null ? _text : await _editor.FlushAsync();
        if (text.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (name, bom, strip) = (_fileName, _bom, _stripJsonc);
        await SetInputAsync("", UntitledName, bom: false);
        Toasts.Show($"Cleared {name} ({MinifierText.FormatSize(Encoding.UTF8.GetByteCount(text))})", icon: "trash", undo: async () =>
        {
            await SetInputAsync(text, name, bom);
            if (strip)
            {
                _stripJsonc = true;
                await RunAsync(live: false);
            }
        });
    }

    // A new input from outside the editor (file, clipboard, sample, clear): the JSONC flag starts off again.
    private async Task SetInputAsync(string text, string fileName, bool bom)
    {
        (_text, _fileName, _bom, _stripJsonc) = (text, fileName, bom, false);
        _restored = false;
        ScheduleSave();
        await RunAsync(live: false);
    }

    // ---- files ----------------------------------------------------------------------------------------------

    private Task OnFileLoadedAsync(string name, long size, bool bom) => InvokeAsync(async () =>
    {
        await SetInputAsync(await Js.TakeTextAsync(), name, bom);
        Toasts.Show($"Opened {name} ({MinifierText.FormatSize(size)})", icon: "file");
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
        _tooLargeToSave = !await State.SetAsync(ToolId, "input", new MinifierInput(_text, _fileName, _stripJsonc));
        await State.SetAsync(ToolId, "options", MinifierOptions.From(Options));
        _optionsSaved = true;
    }

    // ---- view helpers ---------------------------------------------------------------------------------------

    // "0.0 ms" reads as "did not run", so anything under 0.1 ms is shown as "<0.1 ms".
    internal static string FormatDuration(TimeSpan t) => t.TotalMilliseconds < 0.1 ? "<0.1 ms"
        : t.TotalMilliseconds < 1
        ? t.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms"
        : Math.Round(t.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";
}
