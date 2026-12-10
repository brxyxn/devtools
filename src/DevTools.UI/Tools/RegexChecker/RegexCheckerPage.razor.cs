using System.Text;
using System.Text.RegularExpressions;
using DevTools.Core.RegexChecker;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
// System.Text.RegularExpressions has an abstract RegexRunner (the base of compiled engines) too; ours is meant.
using RegexRunner = DevTools.Core.RegexChecker.RegexRunner;

namespace DevTools.UI.Tools.RegexChecker;

/// <summary>One row of the matches table: its 0-based position and the match.</summary>
public sealed record MatchRow(int Index, MatchInfo Match);

/// <summary>
/// The Regex Checker page: a one-line pattern editor with flag chips, the test text on the left (matches
/// highlighted), the matches table and the replace preview on the right. Every change re-runs the pattern on the
/// server, off the render thread, 150 ms after typing stops. Layout in RegexCheckerPage.razor; behaviour here.
/// </summary>
public sealed partial class RegexCheckerPage : IAsyncDisposable
{
    public const string ToolId = "regex";

    /// <summary>Pause after the last keystroke (pattern, text or replacement) before running.</summary>
    public const int DebounceMs = 150;

    /// <summary>Up to this many matches the table renders every row; above, it is virtualised.</summary>
    public const int PlainTableLimit = 500;

    /// <summary>Height of a matches-table row in px (Virtualize's ItemSize, and scrolling a row into view).</summary>
    public const int RowHeight = 27;

    private const string TimeoutSelectId = "rx-timeout";

    // Group underline colours cycle through this many CSS classes (rx-g0 … rx-g5, swatches sw-0 … sw-5).
    private const int GroupColours = 6;

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private RegexInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private IReadOnlyList<SelectOption<int>> _timeoutOptions = [];
    private CodeEditor? _patternEditor;
    private CodeEditor? _textEditor;
    private DotNetObjectReference<RegexCallbacks>? _callbacks;

    // ---- state ----------------------------------------------------------------------------------------------

    private string _pattern = "";
    private string _text = "";
    private string? _sourceName;
    private RegexOptions _options = RegexOptions.None;
    private int _timeoutMs = RegexLimits.DefaultTimeoutMs;
    private string _replacement = "";
    private bool _replaceVisible = true;
    private int _selected;

    private RegexRunResult? _result; // null: not run (no pattern, or text over the limit)
    private IReadOnlyList<MatchRow> _rows = [];
    private IReadOnlyList<EditorHighlight> _matchHighlights = [];
    private IReadOnlyList<EditorHighlight> _selectedHighlight = [];
    private IReadOnlyList<EditorHighlight> _insertedHighlights = [];
    private IReadOnlyList<EditorMarker> _patternMarkers = [];
    private TextPositions _positions = new("");
    private (int Line, int Column) _cursor = (1, 1);
    private bool _restored;
    private string? _restoredNote; // "Restored pattern · last test text (3.2 MB) was too large to keep"
    private string? _tooLarge;
    private bool _loaded;
    private bool _focusTextAtEnd;

    private CancellationTokenSource? _run;
    private CancellationTokenSource? _save;

    private bool IsEmpty => _text.Length == 0;

    private TimeSpan Timeout => TimeSpan.FromMilliseconds(_timeoutMs);

    private KeyPlatform Platform => Shell.Platform;

    private string CSharp => RegexRunner.ToCSharp(_pattern, _options, Timeout);

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();
        _timeoutOptions = RegexLimits.TimeoutChoicesMs.Select(ms => new SelectOption<int>(ms, RegexText.Timeout(ms))).ToList();

        if (await State.GetAsync<RegexSavedState>(ToolId, "state") is { } saved)
        {
            (_pattern, _options, _timeoutMs, _replacement, _replaceVisible, _selected) =
                (saved.Pattern, saved.OptionsValue, saved.TimeoutValue, saved.Replacement, saved.ReplaceVisible, Math.Max(0, saved.SelectedMatch));
            _restored = _pattern.Length > 0;
        }

        if (await State.GetAsync<RegexSavedText>(ToolId, "text") is { } text)
        {
            (_text, _sourceName) = (text.Text, text.SourceName);
            _restored |= _text.Length > 0;
            if (text.SkippedChars > 0)
            {
                _restoredNote = RegexText.TooLargeToKeep(text.SkippedChars);
            }
        }

        if (_restored)
        {
            await RunAsync();
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new RegexCallbacks(OnFileLoadedAsync, OnFileRejectedAsync));
            await Js.InitAsync(_callbacks);
        }

        // Typing in the empty state's textarea switches to the editor; the caret continues at the end there.
        if (_focusTextAtEnd && _textEditor is not null)
        {
            _focusTextAtEnd = false;
            var (line, column) = _positions.At(_text.Length);
            await _textEditor.RevealLineAsync(line, column);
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

    // ---- running --------------------------------------------------------------------------------------------

    private async Task OnPatternChangedAsync(string pattern)
    {
        _pattern = pattern;
        _restored = false;
        ScheduleSave();
        await RunAsync();
    }

    private async Task OnTextChangedAsync(string text)
    {
        _text = text;
        _restored = false;
        ScheduleSave();
        await RunAsync();
    }

    // The user replaced the whole text in one edit: it is no longer that file.
    private void OnTextReplaced() => _sourceName = null;

    private void OnCursorChanged((int Line, int Column) position) => _cursor = position;

    private async Task OnEmptyInputAsync(ChangeEventArgs e)
    {
        _text = e.Value as string ?? "";
        _sourceName = null;
        _focusTextAtEnd = true;
        ScheduleSave();
        await RunAsync();
    }

    private async Task OnReplacementInputAsync(ChangeEventArgs e)
    {
        _replacement = e.Value as string ?? "";
        ScheduleSave();
        await RunAsync(delayMs: DebounceMs);
    }

    /// <summary>
    /// Runs the pattern on a thread-pool thread. A newer run cancels an older one (CancellationToken is .NET's
    /// context.Context) and only the newest result is shown. A run that hits the match timeout takes at most the
    /// timeout, during which the circuit keeps rendering and receiving keystrokes.
    /// </summary>
    private async Task RunAsync(int delayMs = 0)
    {
        _run?.Cancel();
        _run?.Dispose();
        var cts = _run = new CancellationTokenSource();

        _tooLarge = Encoding.UTF8.GetByteCount(_text) > RegexLimits.MaxTextBytes
            ? $"Test text is over the {RegexLimits.MaxTextBytes / 1048576} MB limit"
            : null;
        if (_pattern.Length == 0 || _tooLarge is not null)
        {
            Show(null, _text);
            return;
        }

        var text = _text;
        var request = new RegexRequest(_pattern, text, _options, Timeout, _replaceVisible ? _replacement : null);
        RegexRunResult result;
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cts.Token);
            }

            // DEV NOTE: Task.Run moves the CPU work to the thread pool (like `go run(...)` plus a channel for the
            // result); awaiting it frees the circuit. A catastrophic pattern costs one pool thread for up to the
            // timeout, never the UI.
            result = await Task.Run(() => RegexRunner.Run(request, cts.Token), cts.Token);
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

    private void Show(RegexRunResult? result, string text)
    {
        _result = result;
        _positions = new TextPositions(text);
        _patternMarkers = result switch
        {
            RegexRunResult.SyntaxError e => [PatternMarker(e.Position, e.Length, e.Message, MarkerSeverity.Error)],
            RegexRunResult.TimedOut { Hint: { } h } t => [PatternMarker(h.Start, h.Length, RegexText.TimeoutTitle(t), MarkerSeverity.Warning)],
            _ => [],
        };

        if (result is RegexRunResult.Ok ok)
        {
            _rows = ok.Matches.Select((m, i) => new MatchRow(i, m)).ToList();
            _matchHighlights = MatchHighlights(ok);
            _insertedHighlights = ok.Replaced is { } replaced ? InsertedHighlights(replaced, ok.ReplacedSpans) : [];
            _selected = ok.Matches.Count == 0 ? 0 : Math.Min(_selected, ok.Matches.Count - 1);
        }
        else
        {
            // No stale matches: an error or timeout clears what the last good pattern found.
            (_rows, _matchHighlights, _insertedHighlights) = ([], [], []);
        }

        _selectedHighlight = SelectedHighlight();
        StateHasChanged();
    }

    private EditorMarker PatternMarker(int position, int length, string message, MarkerSeverity severity)
    {
        var start = Math.Clamp(position, 0, Math.Max(0, _pattern.Length - 1));
        var end = Math.Clamp(position + Math.Max(1, length), start + 1, Math.Max(start + 1, _pattern.Length));
        return new EditorMarker(1, start + 1, message, severity, EndColumn: end + 1);
    }

    private List<EditorHighlight> MatchHighlights(RegexRunResult.Ok ok)
    {
        var list = new List<EditorHighlight>();
        for (var i = 0; i < ok.Matches.Count; i++)
        {
            var m = ok.Matches[i];
            var cls = i % 2 == 0 ? "rx-m1" : "rx-m2";
            list.AddRange(_positions.Pieces(m.Index, m.Length).Select(p => new EditorHighlight(p.Line, p.Column, p.EndColumn, cls)));
            for (var g = 0; g < m.Groups.Count; g++)
            {
                if (m.Groups[g] is { } c)
                {
                    list.AddRange(_positions.Pieces(c.Index, c.Length).Select(p => new EditorHighlight(p.Line, p.Column, p.EndColumn, $"rx-g{g % GroupColours}")));
                }
            }
        }

        return list;
    }

    private static List<EditorHighlight> InsertedHighlights(string replaced, IReadOnlyList<(int Start, int Length)> spans)
    {
        var positions = new TextPositions(replaced);
        return spans.Take(RegexLimitsUi.MaxHighlightedReplacements)
            .SelectMany(s => positions.Pieces(s.Start, s.Length))
            .Select(p => new EditorHighlight(p.Line, p.Column, p.EndColumn, "rx-ins"))
            .ToList();
    }

    private IReadOnlyList<EditorHighlight> SelectedHighlight() =>
        _result is RegexRunResult.Ok { Matches.Count: > 0 } ok
            ? _positions.Pieces(ok.Matches[_selected].Index, ok.Matches[_selected].Length).Select(p => new EditorHighlight(p.Line, p.Column, p.EndColumn, "rx-sel")).ToList()
            : [];

    // Before a copy: the result must belong to what is in the editors now, including what was just typed.
    private async Task FlushAsync()
    {
        if (_patternEditor is not null)
        {
            await _patternEditor.FlushAsync();
        }

        if (_textEditor is not null)
        {
            await _textEditor.FlushAsync();
        }
    }

    // ---- matches --------------------------------------------------------------------------------------------

    internal Task NextMatchAsync() => MoveAsync(+1);

    internal Task PreviousMatchAsync() => MoveAsync(-1);

    private async Task MoveAsync(int step)
    {
        if (_result is not RegexRunResult.Ok { Matches.Count: > 0 } ok)
        {
            Toasts.Show("No matches to move between", icon: "info");
            return;
        }

        var count = ok.Matches.Count;
        await SelectAsync(((_selected + step) % count + count) % count);
    }

    internal async Task SelectAsync(int index)
    {
        if (_result is not RegexRunResult.Ok { Matches.Count: > 0 } ok)
        {
            return;
        }

        _selected = Math.Clamp(index, 0, ok.Matches.Count - 1);
        _selectedHighlight = SelectedHighlight();
        ScheduleSave();
        StateHasChanged();

        var m = ok.Matches[_selected];
        var (line, column) = _positions.At(m.Index);
        var (endLine, endColumn) = _positions.At(m.Index + m.Length);
        if (_textEditor is not null)
        {
            await _textEditor.RevealRangeAsync(line, column, endLine, endColumn);
        }

        await Js.ScrollRowIntoViewAsync(_selected, RowHeight);
    }

    // ---- options --------------------------------------------------------------------------------------------

    internal async Task ToggleFlagAsync(RegexOptions flag)
    {
        _options ^= flag;
        var on = _options.HasFlag(flag);
        Toasts.Show($"{flag} {(on ? "on" : "off")}", icon: "regex", duration: TimeSpan.FromSeconds(1.6));
        ScheduleSave();
        await RunAsync();
    }

    internal async Task SetTimeoutAsync(int ms)
    {
        _timeoutMs = ms;
        ScheduleSave();
        await RunAsync();
    }

    internal async Task ToggleReplaceAsync()
    {
        _replaceVisible = !_replaceVisible;
        ScheduleSave();
        await RunAsync();
    }

    // ---- timeout quick fixes --------------------------------------------------------------------------------

    internal Task RewriteAtomicAsync(BacktrackingHint hint) => ReplacePatternSpanAsync(hint, hint.AtomicRewrite);

    internal Task SimplifyAsync(BacktrackingHint hint) => ReplacePatternSpanAsync(hint, hint.Simplified!);

    private async Task ReplacePatternSpanAsync(BacktrackingHint hint, string text)
    {
        var before = _pattern;
        _pattern = string.Concat(_pattern.AsSpan(0, hint.Start), text, _pattern.AsSpan(hint.Start + hint.Length));
        Toasts.Show($"Rewrote {hint.Fragment} as {text}", icon: "sparkles", undo: async () =>
        {
            _pattern = before;
            ScheduleSave();
            await RunAsync();
        });
        ScheduleSave();
        await RunAsync();
    }

    internal async Task UseNonBacktrackingAsync()
    {
        _options = (_options | RegexOptions.NonBacktracking) & ~RegexOptions.RightToLeft;
        Toasts.Show("RegexOptions.NonBacktracking on — linear time, no backreferences or lookarounds", icon: "regex");
        ScheduleSave();
        await RunAsync();
    }

    internal async Task RemoveNonBacktrackingAsync()
    {
        _options &= ~RegexOptions.NonBacktracking;
        ScheduleSave();
        await RunAsync();
    }

    internal async Task IncreaseTimeoutAsync()
    {
        var next = RegexLimits.TimeoutChoicesMs.FirstOrDefault(ms => ms > _timeoutMs);
        if (next == 0)
        {
            Toasts.Show($"{RegexText.Timeout(_timeoutMs)} is the longest timeout", icon: "info");
            return;
        }

        Toasts.Show($"Timeout guard {RegexText.Timeout(next)}", icon: "clock");
        await SetTimeoutAsync(next);
    }

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            RegexCheckerTool.FocusPattern => FocusPatternAsync,
            RegexCheckerTool.NextMatch => NextMatchAsync,
            RegexCheckerTool.PreviousMatch => PreviousMatchAsync,
            RegexCheckerTool.ToggleIgnoreCase => () => ToggleFlagAsync(RegexOptions.IgnoreCase),
            RegexCheckerTool.ToggleMultiline => () => ToggleFlagAsync(RegexOptions.Multiline),
            RegexCheckerTool.ToggleSingleline => () => ToggleFlagAsync(RegexOptions.Singleline),
            RegexCheckerTool.ToggleExplicitCapture => () => ToggleFlagAsync(RegexOptions.ExplicitCapture),
            RegexCheckerTool.ToggleIgnorePatternWhitespace => () => ToggleFlagAsync(RegexOptions.IgnorePatternWhitespace),
            RegexCheckerTool.ToggleRightToLeft => () => ToggleFlagAsync(RegexOptions.RightToLeft),
            RegexCheckerTool.ToggleReplace => ToggleReplaceAsync,
            RegexCheckerTool.CopyCSharp => CopyCSharpAsync,
            RegexCheckerTool.CopyCsv => CopyCsvAsync,
            RegexCheckerTool.CopyResult => CopyResultAsync,
            RegexCheckerTool.OpenFile => Js.OpenFileAsync,
            RegexCheckerTool.Paste => PasteAsync,
            RegexCheckerTool.ChangeTimeout => () => Js.FocusIdAsync(TimeoutSelectId),
            RegexCheckerTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    internal Task FocusPatternAsync() => _patternEditor?.FocusAsync() ?? Task.CompletedTask;

    internal async Task CopyCSharpAsync()
    {
        await FlushAsync();
        await CopyAsync(CSharp, "Copied C# Regex construction");
    }

    internal async Task CopyCsvAsync()
    {
        await FlushAsync();
        if (_result is not RegexRunResult.Ok { Matches.Count: > 0 } ok)
        {
            Toasts.Show("No matches to copy", icon: "info");
            return;
        }

        await CopyAsync(RegexRunner.MatchesToCsv(ok), $"Copied {RegexText.MatchCount(ok.Matches.Count, ok.Matches.Count)} as CSV");
    }

    internal async Task CopyResultAsync()
    {
        await FlushAsync();
        if (_result is not RegexRunResult.Ok { Replaced: { } replaced })
        {
            Toasts.Show(_replaceVisible ? "No replace result to copy" : "Show the replace preview (Alt+R) to get a result", icon: "info");
            return;
        }

        await CopyAsync(replaced, "Copied replaced text");
    }

    private async Task CopyAsync(string text, string toast)
    {
        if (!await Js.CopyAsync(text))
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
            return;
        }

        Toasts.Show(toast, icon: "copy");
    }

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            Toasts.Show($"Clipboard access was blocked — press {new KeyChord("Mod+V").ToDisplayString(KeyPlatform.Windows)} ({new KeyChord("Mod+V").ToDisplayString(KeyPlatform.Mac)} on macOS) in the editor instead",
                icon: "info", duration: TimeSpan.FromSeconds(7));
            if (_textEditor is not null)
            {
                await _textEditor.FocusAsync();
            }

            return;
        }

        var text = await Js.TakeTextAsync();
        if (text.Length == 0)
        {
            Toasts.Show("The clipboard has no text", icon: "info");
            return;
        }

        await SetTextAsync(text, "clipboard");
        Toasts.Show("Pasted test text from the clipboard", icon: "clipboard");
    }

    internal async Task LoadSampleAsync()
    {
        (_pattern, _options, _replacement, _selected) = (RegexSamples.Pattern, RegexOptions.None, RegexSamples.Replacement, 0);
        await SetTextAsync(RegexSamples.Text, RegexSamples.SourceName);
    }

    internal async Task ClearAsync()
    {
        if (_textEditor is not null)
        {
            await FlushAsync();
        }

        if (_pattern.Length == 0 && _text.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (pattern, text, source) = (_pattern, _text, _sourceName);
        _pattern = "";
        await SetTextAsync("", null);
        Toasts.Show("Pattern and test text cleared", icon: "trash", undo: async () =>
        {
            _pattern = pattern;
            await SetTextAsync(text, source);
        });
    }

    /// <summary>Inserts a snippet chip at the pattern's caret, its "…" selected.</summary>
    internal Task InsertSnippetAsync(string snippet) => _patternEditor?.InsertSnippetAsync(snippet) ?? Task.CompletedTask;

    private async Task SetTextAsync(string text, string? source)
    {
        (_text, _sourceName) = (text, source);
        _restored = false;
        ScheduleSave();
        await RunAsync();
    }

    // ---- files ----------------------------------------------------------------------------------------------

    private Task OnFileLoadedAsync(string name, long size) => InvokeAsync(async () =>
    {
        await SetTextAsync(await Js.TakeTextAsync(), name);
        Toasts.Show($"Opened {name}", icon: "file");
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
        await State.SetAsync(ToolId, "state", new RegexSavedState(_pattern, (int)_options, _timeoutMs, _replacement, _replaceVisible, _selected));
        await State.SetAsync(ToolId, "text", _text.Length <= RegexLimits.MaxSavedTextChars
            ? new RegexSavedText(_text, _sourceName)
            : new RegexSavedText("", _sourceName, _text.Length));
    }
}

/// <summary>Display caps of the page.</summary>
internal static class RegexLimitsUi
{
    /// <summary>Inserted-text highlights drawn in the replace preview; the text itself is always complete.</summary>
    public const int MaxHighlightedReplacements = 10_000;
}
