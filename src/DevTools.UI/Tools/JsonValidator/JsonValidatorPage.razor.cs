using System.Globalization;
using System.Text;
using DevTools.Core.Json;
using DevTools.Core.JsonValidator;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Validator = DevTools.Core.JsonValidator.JsonValidator;

namespace DevTools.UI.Tools.JsonValidator;

/// <summary>Persisted text with the name the editor shows (<c>input</c> and <c>schema</c> keys).</summary>
public sealed record NamedText(string Text, string FileName);

/// <summary>
/// The JSON Validator page: one editor, validated 150 ms after typing stops, with a side pane for the result,
/// the Problems list and an optional JSON Schema. Layout in JsonValidatorPage.razor; everything it does is here.
/// </summary>
public sealed partial class JsonValidatorPage : IAsyncDisposable
{
    public const string ToolId = "json-validator";
    public const string UntitledName = "untitled.json";

    /// <summary>Above this size live validation pauses; Mod+Enter still validates.</summary>
    public const long LiveLimitBytes = 10L * 1024 * 1024;

    /// <summary>Pause after the last keystroke before validating (the status bar says so).</summary>
    public const int DebounceMs = 150;

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private ValidatorInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private DotNetObjectReference<ValidatorCallbacks>? _callbacks;

    // ---- state ----------------------------------------------------------------------------------------------

    private string _text = "";
    private string _fileName = UntitledName;
    private bool _bom;
    private bool _schemaOn;
    private string _schemaText = "";
    private string _schemaFileName = "schema.json";
    private List<NamedText> _recentSchemas = [];
    private bool _schemaMenuOpen;

    private JsonValidationResult _result = JsonValidationResult.Empty;
    private IReadOnlyList<EditorMarker> _markers = [];
    private QuickFix? _fix;
    private int _problemIndex = -1;
    private (int Line, int Column) _cursor = (1, 1);
    private bool _restored;
    private Task _saving = Task.CompletedTask;
    private bool _tooLargeToSave;
    private bool _livePaused;
    private bool _loaded;
    private JsonIndent _indent = JsonIndent.TwoSpaces;
    private string _newLine = "\n";

    private CancellationTokenSource? _validation;
    private CancellationTokenSource? _save;

    private bool IsEmpty => string.IsNullOrWhiteSpace(_text);

    private KeyPlatform Platform => Shell.Platform;

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        var input = await State.GetAsync<NamedText>(ToolId, "input");
        _schemaOn = await State.GetAsync<bool?>(ToolId, "schemaEnabled") ?? false;
        var schema = await State.GetAsync<NamedText>(ToolId, "schema");
        _recentSchemas = await State.GetAsync<List<NamedText>>(ToolId, "recentSchemas") ?? [];
        if (schema is not null)
        {
            (_schemaText, _schemaFileName) = (schema.Text, schema.FileName);
        }

        if (input is { Text.Length: > 0 })
        {
            (_text, _fileName) = (input.Text, input.FileName);
            _restored = true;
            await ValidateAsync(manual: false);
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new ValidatorCallbacks(OnFileLoadedAsync, OnFileRejectedAsync));
            await Js.InitAsync(_callbacks);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _validation?.Cancel();
        _validation?.Dispose();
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

    // ---- validation -----------------------------------------------------------------------------------------

    // The user replaced the whole text by hand (select all, then type, paste or delete): it is no longer that
    // file, so the name and BOM go back to a new document's. The text itself arrives next, through OnTextChangedAsync.
    private void OnReplaced()
    {
        _fileName = UntitledName;
        _bom = false;
    }

    private async Task OnTextChangedAsync(string text)
    {
        _text = text;
        _restored = false;
        ScheduleSave();
        var size = Encoding.UTF8.GetByteCount(text);
        _livePaused = size > LiveLimitBytes;
        if (_livePaused)
        {
            return;
        }

        await ValidateAsync(manual: false);
    }

    private async Task OnSchemaChangedAsync(string text)
    {
        _schemaText = text;
        ScheduleSave();
        await ValidateAsync(manual: false);
    }

    /// <summary>
    /// Validates the current text off the render thread. A newer run cancels an older one (CancellationToken is
    /// .NET's context.Context), and a result for text that has changed since is dropped.
    /// </summary>
    private async Task ValidateAsync(bool manual)
    {
        _validation?.Cancel();
        _validation?.Dispose();
        var cts = _validation = new CancellationTokenSource();
        var text = _text;
        var schema = _schemaOn && !string.IsNullOrWhiteSpace(_schemaText) ? _schemaText : null;

        JsonValidationResult result;
        try
        {
            // DEV NOTE: Task.Run moves the CPU work to the thread pool (like `go validate(...)` plus a channel for
            // the result); awaiting it frees the circuit to keep rendering and receiving keystrokes meanwhile.
            result = await Task.Run(() => Validator.Validate(text, schema, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(text, _text) && text != _text)
        {
            return;
        }

        _result = result;
        _indent = result.IsValidJson ? JsonFormatter.DetectIndent(text) : _indent;
        _newLine = JsonFormatter.DetectNewLine(text);
        _fix = result.Syntax is { } syntax ? Validator.SuggestFix(text, syntax) : null;
        _problemIndex = -1;
        _markers = result.Problems.Select(ToMarker).ToList();
        if (manual)
        {
            Toasts.Show($"Validated in {FormatDuration(result.Elapsed)}", icon: "validator");
        }

        StateHasChanged();
    }

    private static EditorMarker ToMarker(JsonProblem p) => new(
        p.Line,
        p.Column,
        p.Path is null ? p.Hint is null ? p.Message : $"{p.Message}\n{p.Hint}" : $"{p.Path}: {p.Message}",
        p.Severity == ProblemSeverity.Error ? MarkerSeverity.Error : MarkerSeverity.Warning,
        EndColumn: p.Column + Math.Max(1, p.Length),
        Inline: p.Inline);

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            JsonValidatorTool.Validate => ValidateNowAsync,
            JsonValidatorTool.Format => FormatAsync,
            JsonValidatorTool.NextProblem => NextProblemAsync,
            JsonValidatorTool.ToggleSchema => ToggleSchemaAsync,
            JsonValidatorTool.CopyProblems => CopyProblemsAsync,
            JsonValidatorTool.OpenFile => () => Js.OpenFileAsync(FileTarget.Input),
            JsonValidatorTool.Paste => PasteAsync,
            JsonValidatorTool.ReadClipboard => ReadClipboardAsync,
            JsonValidatorTool.LoadSample => LoadSampleAsync,
            JsonValidatorTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    private async Task<string> LatestTextAsync() => _editor is null ? _text : await _editor.FlushAsync();

    internal async Task ValidateNowAsync()
    {
        await LatestTextAsync();
        await ValidateAsync(manual: true);
    }

    internal async Task FormatAsync()
    {
        var text = await LatestTextAsync();
        var parsed = JsonSource.Parse(text, JsonSourceOptions.Strict with { BuildTree = false });
        if (parsed.IsEmpty)
        {
            Toasts.Show("Nothing to format", icon: "info");
            return;
        }

        if (parsed.Error is { } error)
        {
            Toasts.Show($"Fix the syntax error first (line {error.At.Line}, column {error.At.Column})", icon: "alert-circle");
            return;
        }

        var indent = JsonFormatter.DetectIndent(text);
        _text = JsonFormatter.Format(text, indent, JsonFormatter.DetectNewLine(text));
        _restored = false;
        Toasts.Show($"Formatted with {indent.Label.ToLowerInvariant()}", icon: "braces");
        ScheduleSave();
        await ValidateAsync(manual: false);
    }

    internal async Task NextProblemAsync()
    {
        if (_result.Problems.Count == 0)
        {
            Toasts.Show(IsEmpty ? "Nothing to validate yet" : "No problems", icon: "check-circle");
            return;
        }

        _problemIndex = (_problemIndex + 1) % _result.Problems.Count;
        await GoToAsync(_result.Problems[_problemIndex]);
    }

    internal async Task GoToAsync(JsonProblem problem)
    {
        _problemIndex = _result.Problems.ToList().IndexOf(problem);
        if (_editor is not null)
        {
            await _editor.RevealLineAsync(problem.Line, problem.Column);
        }
    }

    internal async Task ToggleSchemaAsync()
    {
        _schemaOn = !_schemaOn;
        _schemaMenuOpen = false;
        ScheduleSave();
        await ValidateAsync(manual: false);
    }

    internal async Task CopyProblemsAsync()
    {
        var problems = _result.Problems;
        if (problems.Count == 0)
        {
            Toasts.Show("No problems to copy", icon: "info");
            return;
        }

        var text = Validator.FormatProblems(problems, _fileName);
        if (!await Js.CopyAsync(text))
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
            return;
        }

        Toasts.Show(problems.Count == 1 ? $"Copied 1 problem: {text}" : $"Copied {problems.Count} problems", icon: "copy");
    }

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            ClipboardBlocked();
            return;
        }

        var text = await Js.TakeTextAsync();
        if (_editor is not null)
        {
            await _editor.InsertAtCursorAsync(text);
        }

        Toasts.Show($"Pasted {FormatSize(Encoding.UTF8.GetByteCount(text))} — validating…", icon: "clipboard");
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
        Toasts.Show($"The browser blocked clipboard access. Paste with {new KeyChord("Mod+V").ToDisplayString(Platform)} in the editor instead — that needs no permission.",
            icon: "info", duration: TimeSpan.FromSeconds(7));

    internal async Task LoadSampleAsync()
    {
        if (string.IsNullOrWhiteSpace(_schemaText))
        {
            (_schemaText, _schemaFileName) = (ValidatorSamples.OrderSchema, ValidatorSamples.SchemaFileName);
        }

        await SetInputAsync(ValidatorSamples.Order, ValidatorSamples.OrderFileName, bom: false);
    }

    internal async Task ClearAsync()
    {
        var text = await LatestTextAsync();
        if (text.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (name, bom, cursor) = (_fileName, _bom, _cursor);
        await SetInputAsync("", UntitledName, bom: false);
        Toasts.Show($"Cleared {name} ({FormatSize(Encoding.UTF8.GetByteCount(text))})", icon: "trash", undo: async () =>
        {
            await SetInputAsync(text, name, bom);
            if (_editor is not null)
            {
                await _editor.RevealLineAsync(cursor.Line, cursor.Column);
            }
        });
    }

    internal async Task ApplyFixAsync()
    {
        if (_fix is not { } fix || _editor is null)
        {
            return;
        }

        await _editor.InsertTextAsync(fix.At.Line, fix.At.Column, fix.Insert);
        await LatestTextAsync();
        Toasts.Show($"Inserted {fix.Insert} at line {fix.At.Line}, column {fix.At.Column}", icon: "sparkles", undo: () => _editor.UndoAsync());
    }

    private async Task SetInputAsync(string text, string fileName, bool bom)
    {
        _text = text;
        _fileName = fileName;
        _bom = bom;
        _restored = false;
        _livePaused = Encoding.UTF8.GetByteCount(text) > LiveLimitBytes;
        ScheduleSave();
        if (_livePaused)
        {
            _result = JsonValidationResult.Empty with { IsEmpty = false };
            _markers = [];
            StateHasChanged();
            return;
        }

        await ValidateAsync(manual: false);
    }

    // ---- files ----------------------------------------------------------------------------------------------

    private Task OnFileLoadedAsync(FileTarget target, string name, long size, bool bom) => InvokeAsync(async () =>
    {
        var text = await Js.TakeTextAsync();
        if (target == FileTarget.Schema)
        {
            await UseSchemaAsync(new NamedText(text, name));
            return;
        }

        await SetInputAsync(text, name, bom);
        Toasts.Show($"Opened {name} ({FormatSize(size)})", icon: "file");
    });

    private Task OnFileRejectedAsync(string message) => InvokeAsync(() =>
    {
        Toasts.Show(message, icon: "alert-circle");
        StateHasChanged();
    });

    // ---- schema source --------------------------------------------------------------------------------------

    internal async Task UseSchemaAsync(NamedText schema)
    {
        _schemaMenuOpen = false;
        (_schemaText, _schemaFileName) = (schema.Text, schema.FileName);
        _recentSchemas.RemoveAll(s => s.Text == schema.Text);
        _recentSchemas.Insert(0, schema);
        if (_recentSchemas.Count > 5)
        {
            _recentSchemas.RemoveRange(5, _recentSchemas.Count - 5);
        }

        ScheduleSave();
        await ValidateAsync(manual: false);
    }

    internal async Task PasteSchemaAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            _schemaMenuOpen = false;
            ClipboardBlocked();
            return;
        }

        await UseSchemaAsync(new NamedText(await Js.TakeTextAsync(), "pasted.schema.json"));
    }

    internal Task OpenSchemaFileAsync()
    {
        _schemaMenuOpen = false;
        return Js.OpenFileAsync(FileTarget.Schema);
    }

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

    // A save starts only once the previous one has finished. Each write opens its own SQLite connection, so two saves
    // running at once (a slow disk, typing again right after the 500 ms) could land in any order and leave an older
    // value stored.
    // DEV NOTE: keeping the last save's Task and awaiting it first is TypeScript's `this.saving = this.saving.then(save)`
    // promise chain. Everything here runs on the circuit's dispatcher (one thread at a time), so no lock is needed.
    private Task SaveAsync() => _saving = SaveAfterAsync(_saving);

    private async Task SaveAfterAsync(Task previous)
    {
        try
        {
            await previous;
        }
        catch (Exception)
        {
            // That save's own caller already saw its failure; this one still writes the latest state.
        }

        _tooLargeToSave = !await State.SetAsync(ToolId, "input", new NamedText(_text, _fileName));
        await State.SetAsync(ToolId, "schemaEnabled", _schemaOn);
        await State.SetAsync(ToolId, "schema", new NamedText(_schemaText, _schemaFileName));
        await State.SetAsync(ToolId, "recentSchemas", _recentSchemas);
    }

    // ---- view helpers ---------------------------------------------------------------------------------------

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    // "0.0 ms" reads as "did not run", so anything under 0.1 ms is shown as "<0.1 ms".
    internal static string FormatDuration(TimeSpan t) => t.TotalMilliseconds < 0.1 ? "<0.1 ms"
        : t.TotalMilliseconds < 1
        ? t.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms"
        : Math.Round(t.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";

    internal static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
}
