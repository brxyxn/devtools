using System.Text;
using DevTools.Core.Json;
using DevTools.Core.JsonViewer;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using DevTools.UI.Tools.JsonValidator;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonViewer;

/// <summary>
/// The JSON Viewer page: a read-only, virtualized tree of any JSON with search, fold, copy value / path, and a Raw
/// view that edits the source. Layout in JsonViewerPage.razor; everything it does is here.
/// </summary>
public sealed partial class JsonViewerPage : IAsyncDisposable
{
    public const string ToolId = "json-viewer";
    public const string UntitledName = "untitled.json";

    /// <summary>Raw edits re-parse this long after typing stops.</summary>
    public const int RawDebounceMs = 300;

    /// <summary>Search runs this long after typing stops.</summary>
    public const int SearchDebounceMs = 150;

    /// <summary>Tree row height in px; also in json-viewer.css and jsonViewer.js.</summary>
    public const int RowHeight = 24;

    // Expanded paths carried across a re-parse in this session (the saved state keeps fewer).
    private const int MaxCarriedExpanded = 20_000;

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private ViewerInterop Js { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private DotNetObjectReference<ViewerCallbacks>? _callbacks;

    // ---- document ---------------------------------------------------------------------------------------------

    private string _text = "";
    private string _fileName = UntitledName;
    private JsonTreeBuildResult _build = new(null, null, [], false, TimeSpan.Zero);
    private JsonDocumentIndex? _index;
    private bool _building;
    private bool _restored;
    private bool _loaded;
    private bool _tooLargeToSave;

    // ---- tree -------------------------------------------------------------------------------------------------

    private HashSet<int> _expanded = [];
    private List<int> _rows = [];
    private int _selected = -1;
    private (int Id, NodeDetails Details)? _details;

    // ---- view -------------------------------------------------------------------------------------------------

    private string _mode = ViewerView.Tree;
    private PathStyle _pathStyle = PathStyle.JsonPath;
    private (int Line, int Column) _cursor = (1, 1);
    private bool _revealInEditor;

    // ---- search -----------------------------------------------------------------------------------------------

    private string _query = "";
    private SearchScope _scope = SearchScope.KeysAndValues;
    private SearchResult _search = SearchResult.None;
    private HashSet<int> _matchSet = [];
    private int _matchIndex = -1;

    private CancellationTokenSource? _buildCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _save;

    private bool IsEmpty => string.IsNullOrWhiteSpace(_text);

    private bool IsRaw => _mode == ViewerView.Raw;

    private bool HasError => _build.Error is not null;

    /// <summary>The tree and its search bar are on screen (a valid document in Tree view).</summary>
    private bool ShowsTree => !IsRaw && _index is not null && !HasError;

    private KeyPlatform Platform => Shell.Platform;

    // ---- lifecycle --------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);

        var view = await State.GetAsync<ViewerView>(ToolId, "view") ?? new ViewerView();
        _mode = view.Mode == ViewerView.Raw ? ViewerView.Raw : ViewerView.Tree;
        _pathStyle = view.Style;
        var search = await State.GetAsync<ViewerSearch>(ToolId, "search") ?? new ViewerSearch();
        (_query, _scope) = (search.Query, search.ToScope());
        _actions = BuildActions();

        var input = await State.GetAsync<ViewerInput>(ToolId, "input");
        if (input is { Text.Length: > 0 })
        {
            var tree = await State.GetAsync<ViewerTreeState>(ToolId, "treeState");
            (_text, _fileName) = (input.Text, input.FileName);
            _restored = true;
            await RebuildAsync(tree, moveToFirstMatch: false);
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new ViewerCallbacks(OnFileLoadedAsync, OnFileRejectedAsync, OnTreePasteAsync));
            await Js.InitAsync(_callbacks);
        }

        // Tree → Raw: put the editor's caret on the selected node once the editor is visible.
        if (_revealInEditor && _editor is not null)
        {
            _revealInEditor = false;
            if (_index is not null && _selected >= 0)
            {
                var at = _index.Nodes[_selected].At;
                var start = _index.Nodes[_selected].HasKey ? _index.PositionAt(_index.Nodes[_selected].KeyStart) : at;
                await _editor.RevealLineAsync(start.Line, start.Column);
            }

            await _editor.FocusAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _buildCts?.Cancel();
        _buildCts?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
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

    // In Raw view, Mod+F, F3 and Mod+Shift+[ / ] belong to the editor (Find, next match, fold), so those actions keep
    // their palette entries but lose their keys.
    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            JsonViewerTool.Search => FocusSearchAsync,
            JsonViewerTool.NextMatch => () => MoveMatchAsync(+1),
            JsonViewerTool.PreviousMatch => () => MoveMatchAsync(-1),
            JsonViewerTool.CopyValue => CopyValueAsync,
            JsonViewerTool.CopyPath => CopyPathAsync,
            JsonViewerTool.ExpandAll => ExpandAllAsync,
            JsonViewerTool.CollapseAll => CollapseAllAsync,
            JsonViewerTool.ToggleView => ToggleViewAsync,
            JsonViewerTool.OpenFile => Js.OpenFileAsync,
            JsonViewerTool.Paste => PasteAsync,
            JsonViewerTool.ReadClipboard => ReadClipboardAsync,
            JsonViewerTool.LoadSample => LoadSampleAsync,
            JsonViewerTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions
            .Select(a => IsRaw && JsonViewerTool.TreeOnlyKeys.Contains(a.Id) ? a with { Keys = null } : a)
            .Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id))))
            .ToList();
    }

    // ---- building the tree ------------------------------------------------------------------------------------

    /// <summary>
    /// Parses the current text off the render thread and rebuilds the tree. The fold and selection come from
    /// <paramref name="restore"/> when given (a restart), else from the previous tree's paths (a Raw edit), else the
    /// starting fold. A newer build cancels an older one.
    /// </summary>
    private async Task RebuildAsync(ViewerTreeState? restore, bool moveToFirstMatch)
    {
        var carried = restore ?? CaptureTreeState(MaxCarriedExpanded);
        _buildCts?.Cancel();
        _buildCts?.Dispose();
        var cts = _buildCts = new CancellationTokenSource();
        var text = _text;

        JsonTreeBuildResult build;
        _building = true;
        try
        {
            // DEV NOTE: Task.Run is `go build(...)` with the result coming back through the await; the circuit keeps
            // rendering and receiving events meanwhile.
            build = await Task.Run(() => JsonDocumentIndex.Build(text, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_buildCts, cts))
            {
                _building = false;
            }
        }

        if (!ReferenceEquals(text, _text))
        {
            return;
        }

        _build = build;
        _details = null;
        if (build.Index is not { } index)
        {
            // An error or an empty text: keep the fold of the last good tree for when the text is fixed.
            _index = null;
            _rows = [];
            _search = SearchResult.None;
            _matchSet = [];
            _matchIndex = -1;
            _pendingTreeState = carried ?? _pendingTreeState;
            return;
        }

        _index = index;
        var state = carried ?? _pendingTreeState;
        _pendingTreeState = null;
        _expanded = state is null ? VisibleRows.InitialExpansion(index) : FromPaths(index, state.Expanded);
        _selected = state?.Selected is { } path && index.FindByPath(path) is { } id ? id : 0;
        await RunSearchAsync(moveToFirstMatch);
        RefreshRows();
    }

    // The fold of a tree that could not be rebuilt yet (bad JSON in Raw view): applied when the text parses again.
    private ViewerTreeState? _pendingTreeState;

    private ViewerTreeState? CaptureTreeState(int maxExpanded)
    {
        if (_index is not { } index)
        {
            return null;
        }

        var expanded = _expanded.Order().Take(maxExpanded).Select(id => JsonPathFormatter.Format(index, id, PathStyle.JsonPath)).ToList();
        var selected = _selected >= 0 ? JsonPathFormatter.Format(index, _selected, PathStyle.JsonPath) : null;
        return new ViewerTreeState(expanded, selected);
    }

    private static HashSet<int> FromPaths(JsonDocumentIndex index, IReadOnlyList<string> paths)
    {
        var set = new HashSet<int>();
        foreach (var path in paths)
        {
            if (index.FindByPath(path) is { } id && index.Nodes[id].IsContainer)
            {
                set.Add(id);
            }
        }

        return set;
    }

    private void RefreshRows()
    {
        if (_index is null)
        {
            _rows = [];
            return;
        }

        // DEV NOTE: Virtualize needs an ICollection<T>; Compute builds a List<int>, so no copy is made here.
        var rows = VisibleRows.Compute(_index, _expanded);
        _rows = rows as List<int> ?? [.. rows];
    }

    // ---- inputs -----------------------------------------------------------------------------------------------

    private async Task SetDocumentAsync(string text, string fileName)
    {
        _text = text;
        _fileName = fileName;
        _restored = false;
        _index = null;
        _pendingTreeState = null;
        ScheduleSave();
        await RebuildAsync(null, moveToFirstMatch: false);
    }

    private bool WithinLimit(string text)
    {
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes <= ViewerText.MaxInputBytes)
        {
            return true;
        }

        Toasts.Show(ViewerText.TooLarge(bytes), icon: "alert-circle");
        return false;
    }

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            ClipboardBlocked();
            return;
        }

        await PastedAsync(await Js.TakeTextAsync());
    }

    private async Task PastedAsync(string text)
    {
        if (!WithinLimit(text))
        {
            return;
        }

        await SetDocumentAsync(text, UntitledName);
        if (!IsEmpty)
        {
            Toasts.Show(ViewerText.Pasted(Encoding.UTF8.GetByteCount(text), _build.Elapsed), icon: "clipboard");
        }
    }

    internal async Task ReadClipboardAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            ClipboardBlocked();
            return;
        }

        var text = await Js.TakeTextAsync();
        if (WithinLimit(text))
        {
            await SetDocumentAsync(text, UntitledName);
        }
    }

    private void ClipboardBlocked() =>
        Toasts.Show($"The browser blocked clipboard access. Paste with {new KeyChord("Mod+V").ToDisplayString(Platform)} instead — that needs no permission.",
            icon: "info", duration: TimeSpan.FromSeconds(7));

    internal Task LoadSampleAsync() => SetDocumentAsync(ViewerSamples.Orders, ViewerSamples.FileName);

    /// <summary>The empty state's "Type in Raw view": an empty, editable document.</summary>
    internal async Task TypeInRawAsync()
    {
        await SetModeAsync(ViewerView.Raw);
        if (_editor is not null)
        {
            await _editor.FocusAsync();
        }
    }

    internal async Task ClearAsync()
    {
        var text = await LatestTextAsync();
        if (text.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var (name, tree) = (_fileName, CaptureTreeState(MaxCarriedExpanded));
        await SetDocumentAsync("", UntitledName);
        Toasts.Show(ViewerText.Cleared(name, text), icon: "trash", undo: async () =>
        {
            _text = text;
            _fileName = name;
            ScheduleSave();
            await RebuildAsync(tree, moveToFirstMatch: false);
            StateHasChanged();
        });
    }

    private Task OnFileLoadedAsync(string name, long size) => InvokeAsync(async () =>
    {
        var text = await Js.TakeTextAsync();
        await SetDocumentAsync(text, name);
        Toasts.Show($"Opened {name} ({ViewerText.Size(size)})", icon: "file");
        StateHasChanged();
    });

    private Task OnFileRejectedAsync(string message) => InvokeAsync(() =>
    {
        Toasts.Show(message, icon: "alert-circle");
        StateHasChanged();
    });

    private Task OnTreePasteAsync() => InvokeAsync(async () =>
    {
        await PastedAsync(await Js.TakeTextAsync());
        StateHasChanged();
    });

    // ---- Raw view ---------------------------------------------------------------------------------------------

    private async Task<string> LatestTextAsync() => _editor is null ? _text : await _editor.FlushAsync();

    // A typed or edited document; a file name it came with no longer describes it once replaced by hand.
    private async Task OnRawChangedAsync(string text)
    {
        if (text == _text)
        {
            return;
        }

        _text = text;
        _restored = false;
        ScheduleSave();
        await RebuildAsync(null, moveToFirstMatch: false);
    }

    private void OnReplaced() => _fileName = UntitledName;

    private void OnCursorChanged((int Line, int Column) position) => _cursor = position;

    internal Task ToggleViewAsync() => SetModeAsync(IsRaw ? ViewerView.Tree : ViewerView.Raw);

    internal async Task SetModeAsync(string mode)
    {
        if (mode == _mode)
        {
            return;
        }

        if (mode == ViewerView.Tree)
        {
            // Raw → Tree: take the latest text, then select the innermost node at the caret.
            await LatestTextAsync();
            // The cursor callback is throttled (100 ms): ask the editor directly, or switching right after moving
            // the caret would select the node under its previous position.
            if (_editor is not null && await _editor.GetCursorAsync() is { } caret)
            {
                _cursor = caret;
            }

            _mode = mode;
            _actions = BuildActions();
            if (_index is not null)
            {
                await SelectAsync(_index.NodeAt(new TextPosition(_cursor.Line, _cursor.Column)), reveal: true, focus: true);
            }
        }
        else
        {
            _mode = mode;
            _actions = BuildActions();
            _revealInEditor = true;
        }

        ScheduleSave();
    }

    internal async Task GoToErrorAsync()
    {
        if (_build.Error is { } error && _editor is not null)
        {
            await _editor.RevealLineAsync(error.At.Line, error.At.Column);
            await _editor.FocusAsync();
        }
    }

    /// <summary>Hands the text to the JSON Validator (its saved <c>input</c>) and opens it.</summary>
    internal async Task OpenInValidatorAsync()
    {
        var text = await LatestTextAsync();
        await State.SetAsync(JsonValidatorPage.ToolId, "input", new NamedText(text, _fileName));
        Navigation.NavigateTo("/tools/json-validator");
    }

    internal async Task CopyAllAsync()
    {
        var text = await LatestTextAsync();
        if (await Js.CopyAsync(text))
        {
            Toasts.Show($"Copied {ViewerText.Size(Encoding.UTF8.GetByteCount(text))}", icon: "copy");
        }
        else
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
        }
    }

    private IReadOnlyList<EditorMarker> Markers => _build.Error is { } e
        ? [new EditorMarker(e.At.Line, e.At.Column, e.Hint is null ? e.Message : $"{e.Message}\n{e.Hint}", MarkerSeverity.Error,
            EndColumn: e.At.Column + Math.Max(1, e.Length), Inline: ViewerText.InlineError(e))]
        : [];

    // ---- tree interaction -------------------------------------------------------------------------------------

    internal Task ToggleAsync(int id)
    {
        if (_index is null || !_index.Nodes[id].IsContainer || _index.Nodes[id].ChildCount == 0)
        {
            return Task.CompletedTask;
        }

        if (!_expanded.Remove(id))
        {
            _expanded.Add(id);
        }
        else if (_selected > id && _selected < _index.SubtreeEnd(id))
        {
            // Collapsing hides the selected row: select the container instead.
            _selected = id;
            _details = null;
        }

        RefreshRows();
        ScheduleSave();
        return Task.CompletedTask;
    }

    /// <summary>Selects a node, opening its ancestors so it is on screen, and optionally scrolls to it.</summary>
    internal async Task SelectAsync(int id, bool reveal, bool focus = false)
    {
        if (_index is null)
        {
            return;
        }

        var opened = false;
        foreach (var ancestor in _index.Ancestors(id))
        {
            opened |= _expanded.Add(ancestor);
        }

        if (opened)
        {
            RefreshRows();
        }

        _selected = id;
        _details = null;
        ScheduleSave();
        if (reveal)
        {
            // Render first, so the virtualized list knows its new height before it is scrolled.
            StateHasChanged();
            await Js.RevealRowAsync(Math.Max(0, _rows.BinarySearch(id)), focus);
        }
    }

    internal Task OnRowClickAsync(int id) => SelectAsync(id, reveal: false);

    // WAI-ARIA tree keys: ↑/↓ move, → opens or steps into, ← closes or steps out, Home / End.
    internal async Task OnTreeKeyDownAsync(KeyboardEventArgs e)
    {
        if (_index is null || _rows.Count == 0 || e.CtrlKey || e.MetaKey || e.AltKey)
        {
            return;
        }

        var row = Math.Max(0, _rows.BinarySearch(Math.Max(0, _selected)));
        var node = _index.Nodes[_rows[row]];
        switch (e.Key)
        {
            case "ArrowDown":
                await SelectAsync(_rows[Math.Min(row + 1, _rows.Count - 1)], reveal: true);
                break;
            case "ArrowUp":
                await SelectAsync(_rows[Math.Max(row - 1, 0)], reveal: true);
                break;
            case "Home":
                await SelectAsync(_rows[0], reveal: true);
                break;
            case "End":
                await SelectAsync(_rows[^1], reveal: true);
                break;
            case "ArrowRight":
                if (node.IsContainer && node.ChildCount > 0)
                {
                    if (_expanded.Contains(node.Id))
                    {
                        await SelectAsync(node.Id + 1, reveal: true);
                    }
                    else
                    {
                        await ToggleAsync(node.Id);
                    }
                }

                break;
            case "ArrowLeft":
                if (node.IsContainer && _expanded.Contains(node.Id))
                {
                    await ToggleAsync(node.Id);
                }
                else if (node.Parent >= 0)
                {
                    await SelectAsync(node.Parent, reveal: true);
                }

                break;
        }
    }

    internal Task ExpandAllAsync()
    {
        if (_index is null)
        {
            return Task.CompletedTask;
        }

        _expanded = VisibleRows.All(_index);
        RefreshRows();
        ScheduleSave();
        return Task.CompletedTask;
    }

    internal Task CollapseAllAsync()
    {
        if (_index is null)
        {
            return Task.CompletedTask;
        }

        // Everything below the root closes; the root stays open so its children are visible.
        _expanded = _index.Nodes[0].ChildCount > 0 ? [0] : [];
        _selected = _selected >= 0 && _index.Nodes[_selected].Depth > 1 ? _index.Ancestors(_selected)[1] : _selected;
        _details = null;
        RefreshRows();
        ScheduleSave();
        return Task.CompletedTask;
    }

    // ---- inspector --------------------------------------------------------------------------------------------

    private NodeDetails? Details
    {
        get
        {
            if (_index is null || _selected < 0 || _selected >= _index.Nodes.Count)
            {
                return null;
            }

            if (_details is not { } cached || cached.Id != _selected)
            {
                _details = (_selected, JsonNodeDescriber.Describe(_index, _selected));
            }

            return _details.Value.Details;
        }
    }

    private string SelectedPath => _index is not null && _selected >= 0 ? JsonPathFormatter.Format(_index, _selected, _pathStyle) : "";

    internal void SetPathStyle(PathStyle style)
    {
        _pathStyle = style;
        ScheduleSave();
    }

    internal async Task CopyValueAsync()
    {
        if (Details is not { } details)
        {
            Toasts.Show("Select a node first", icon: "info");
            return;
        }

        if (await Js.CopyAsync(details.CopyValue))
        {
            Toasts.Show(ViewerText.CopiedValue(details.CopyValue), icon: "copy");
        }
        else
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
        }
    }

    internal async Task CopyPathAsync()
    {
        if (Details is null)
        {
            Toasts.Show("Select a node first", icon: "info");
            return;
        }

        var path = SelectedPath;
        if (await Js.CopyAsync(path))
        {
            Toasts.Show($"Copied path: {path}", icon: "link");
        }
        else
        {
            Toasts.Show("The browser blocked clipboard access", icon: "alert-circle");
        }
    }

    // ---- search -----------------------------------------------------------------------------------------------

    internal async Task FocusSearchAsync()
    {
        if (ShowsTree)
        {
            await Js.FocusSearchAsync();
        }
    }

    private void OnQueryInput(ChangeEventArgs e)
    {
        _query = e.Value as string ?? "";
        ScheduleSave();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = _searchCts = new CancellationTokenSource();
        _ = InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(SearchDebounceMs, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await RunSearchAsync(moveToFirstMatch: true);
            StateHasChanged();
        });
    }

    internal async Task SetScopeAsync(SearchScope scope)
    {
        _scope = scope;
        ScheduleSave();
        await RunSearchAsync(moveToFirstMatch: true);
    }

    /// <summary>Runs the current query; with <paramref name="moveToFirstMatch"/> the first hit is selected and shown.</summary>
    private async Task RunSearchAsync(bool moveToFirstMatch)
    {
        if (_index is not { } index || _query.Length == 0)
        {
            _search = SearchResult.None;
            _matchSet = [];
            _matchIndex = -1;
            return;
        }

        var (query, scope) = (_query, _scope);
        SearchResult result;
        try
        {
            result = await Task.Run(() => index.Search(query, scope));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(index, _index) || query != _query || scope != _scope)
        {
            return;
        }

        _search = result;
        _matchSet = [.. result.MatchIds];
        var at = result.MatchIds is List<int> list ? list.BinarySearch(_selected) : -1;
        _matchIndex = result.MatchIds.Count == 0 ? -1 : moveToFirstMatch || at < 0 ? 0 : at;
        if (moveToFirstMatch && _matchIndex >= 0)
        {
            await SelectAsync(result.MatchIds[0], reveal: true);
        }
    }

    internal async Task MoveMatchAsync(int step)
    {
        var total = _search.MatchIds.Count;
        if (!ShowsTree || total == 0)
        {
            if (ShowsTree)
            {
                Toasts.Show(_query.Length == 0 ? "Type something to search for first" : "No matches", icon: "info");
            }

            return;
        }

        // From a selection that is not a match, F3 goes to the next match below it (Shift+F3 to the one above).
        var current = _matchIndex >= 0 && _search.MatchIds[_matchIndex] == _selected ? _matchIndex : -1;
        if (current < 0)
        {
            var below = _search.MatchIds is List<int> list ? list.BinarySearch(_selected) : -1;
            below = below >= 0 ? below : ~below;
            _matchIndex = step > 0 ? below % total : (below - 1 + total) % total;
        }
        else
        {
            _matchIndex = (current + step + total) % total;
        }

        var id = _search.MatchIds[_matchIndex];
        await SelectAsync(id, reveal: true);
        Toasts.Show(ViewerText.MatchToast(_matchIndex, total, JsonPathFormatter.Format(_index!, id, PathStyle.JsonPath)),
            icon: step > 0 ? "arrow-down" : "arrow-up");
    }

    private async Task OnSearchKeyDownAsync(KeyboardEventArgs e)
    {
        if (e.Key == "Enter")
        {
            // A query still inside the debounce runs first, so Enter never walks the previous query's matches.
            if (_searchCts is not null && _search.MatchIds.Count == 0 && _query.Length > 0)
            {
                await RunSearchAsync(moveToFirstMatch: true);
                return;
            }

            await MoveMatchAsync(e.ShiftKey ? -1 : +1);
        }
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

            // Nothing on screen depends on the save, but bUnit's WaitForAssertion only re-checks after a render.
            StateHasChanged();
        });
    }

    private async Task SaveAsync()
    {
        var bytes = Encoding.UTF8.GetByteCount(_text);
        _tooLargeToSave = bytes > ViewerText.MaxSavedBytes;
        if (!_tooLargeToSave)
        {
            _tooLargeToSave = !await State.SetAsync(ToolId, "input", new ViewerInput(_text, _fileName));
        }
        else
        {
            await State.DeleteAsync(ToolId, "input");
        }

        await State.SetAsync(ToolId, "view", new ViewerView(_mode, ViewerView.Format(_pathStyle)));
        await State.SetAsync(ToolId, "search", new ViewerSearch(_query, ViewerSearch.From(_scope)));
        var tree = CaptureTreeState(ViewerText.MaxSavedExpanded) ?? _pendingTreeState;
        if (tree is not null)
        {
            await State.SetAsync(ToolId, "treeState", tree);
        }
        else if (IsEmpty)
        {
            await State.DeleteAsync(ToolId, "treeState");
        }
    }
}
