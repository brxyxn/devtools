using System.Globalization;
using DevTools.Core.Mermaid;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Mermaid;

/// <summary>
/// The Mermaid Editor page: one diagram open at a time (saved in SQLite through <see cref="IDiagramRepository"/>, or
/// not saved yet), its working copy autosaved to tool state, a live preview rendered by mermaid.js, and export. Layout
/// in MermaidPage.razor; everything it does is here.
/// </summary>
public sealed partial class MermaidPage : IAsyncDisposable
{
    public const string ToolId = "mermaid";
    public const string UiKey = "ui";
    public const string ExportKey = "export";
    public const string NewDraftKey = "draft:new";
    private const string SourceTab = "source";
    private const string PreviewTab = "preview";

    /// <summary>Tool-state key of a diagram's working copy: <c>draft:&lt;id&gt;</c>, or <c>draft:new</c> before its first save.</summary>
    public static string DraftKey(Guid? id) => id is { } g ? $"draft:{g}" : NewDraftKey;

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private IDiagramRepository Diagrams { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;
    [Inject] private TimeProvider Clock { get; set; } = default!;
    [Inject] private MermaidInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private DotNetObjectReference<MermaidCallbacks>? _callbacks;
    private bool _loaded;
    private bool _jsReady;
    private bool _disposed;

    // ---- the open diagram -------------------------------------------------------------------------------------

    private bool _open;
    private Guid? _id;
    private string _name = DiagramNames.Untitled;
    private string _source = "";
    // New diagrams start on Mermaid's light "default" theme (v1.9.1): diagrams are mostly shared with other teams, who
    // expect the usual Mermaid look on white, whatever theme the app is in. Saved diagrams keep the theme they have.
    internal const DiagramTheme NewDiagramTheme = DiagramTheme.Default;

    private DiagramTheme _theme = NewDiagramTheme;

    /// <summary>The row as last saved; null for a diagram that was never saved.</summary>
    private Diagram? _saved;

    /// <summary>Bumped whenever another diagram is opened: recreates the editor (fresh undo history) and ignores late edits from the old one.</summary>
    private int _gen;

    private (int Line, int Column) _cursor = (1, 1);
    private bool _restored;
    private DateTime? _savedAt;

    // ---- the drawer -------------------------------------------------------------------------------------------

    private IReadOnlyList<DiagramSummary> _list = [];
    private string _filter = "";
    private HashSet<Guid> _draftIds = [];
    private MermaidDraft? _newDraft;
    private bool _drawerOpen = true;
    private bool _narrow;

    // ---- layout -----------------------------------------------------------------------------------------------

    private double _split = MermaidLimits.DefaultSplit;
    private string _tab = SourceTab;
    private bool _menuOpen;
    private bool _naming;
    private string _nameInput = "";
    private string? _nameError;

    // ---- rendering --------------------------------------------------------------------------------------------

    private int _renderSeq;
    private bool _renderBusy;
    private bool _rendering;
    private bool _rendered;
    private double? _renderMs;
    private MermaidProblem? _problem;
    private double _zoom = 1;
    private DiagramSize _size = new(0, 0);
    private bool _canvasAttached;
    private bool _fitAfterRender;
    private bool _focusName;

    // ---- export -----------------------------------------------------------------------------------------------

    private bool _exportOpen;
    private ExportPrefs _export = new();
    private string _exportName = "";
    private bool _exportNameEdited;
    private bool _exportPreviewPending;
    private (string FileName, IReadOnlyList<(int Line, string Source)> Blocks)? _mdPick;

    private CancellationTokenSource? _draftSave;

    private static readonly IReadOnlyList<SelectOption<DiagramTheme>> _themeOptions =
        Enum.GetValues<DiagramTheme>().Select(t => new SelectOption<DiagramTheme>(t, MermaidText.Theme(t))).ToList();

    private IReadOnlyList<SelectOption<ExportTheme>> ExportThemeOptions =>
    [
        new(ExportTheme.AsPreviewed, $"As previewed ({MermaidText.Theme(_theme)})"),
        new(ExportTheme.ForceLight, "Force light"),
        new(ExportTheme.ForceDark, "Force dark"),
    ];

    private KeyPlatform Platform => Shell.Platform;

    // The drawer's + tooltip (v1.14.0): "New diagram  Ctrl+N" in the desktop window, "New diagram  Alt+N" in a browser tab.
    private KeyChord NewKeys => Shell.DesktopKeyboard ? DesktopKeyboard.New : MermaidTool.NewKeys;

    // aria-keyshortcuts uses the DOM key names ("Control", "Meta"), not the labels; both bindings work in the desktop window.
    private string NewAriaKeys => Shell.DesktopKeyboard ? $"{(Platform == KeyPlatform.Mac ? "Meta" : "Control")}+N Alt+N" : "Alt+N";

    private static TimeZoneInfo Zone => TimeZoneInfo.Local;

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    /// <summary>The source or theme differs from the saved row, or the diagram was never saved.</summary>
    private bool IsDirty => _open && (_saved is null || _source != _saved.Source || _theme != _saved.Theme);

    /// <summary>A parse error while an older diagram is still shown.</summary>
    private bool IsStale => _problem is not null && _rendered;

    private string StaleDetail => string.Join(" · ", new[] { _rendered ? "Showing previous preview" : null, IsDirty ? "unsaved changes" : null }.OfType<string>());

    private string SplitCss => _split.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    // A List (an ICollection), as <Virtualize Items> needs; filtered in memory over the names.
    private List<DiagramSummary> Visible => _list.Where(d => Matches(d.Name)).ToList();

    private bool Matches(string name) => _filter.Length == 0 || name.Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase);

    private ExportOptions DialogOptions => new(_export.Format, _export.Scale, _export.Transparent, _export.Theme,
        (_exportName.Trim().Length == 0 ? DiagramNames.ExportStem(_name, _export.Format, _export.Scale) : _exportName.Trim()) + DiagramNames.ExportExtension(_export.Format));

    private IReadOnlyList<EditorMarker> Markers => _problem is not { } p ? [] : [MarkerFor(p)];

    // ---- lifecycle --------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        var ui = await State.GetAsync<MermaidUi>(ToolId, UiKey) ?? new MermaidUi();
        _split = MermaidLimits.ClampSplit(ui.SplitPercent);
        _drawerOpen = ui.DrawerOpen;
        _tab = ui.NarrowTab == PreviewTab ? PreviewTab : SourceTab;
        _draftIds = [.. ui.DraftIds ?? []];
        _export = await State.GetAsync<ExportPrefs>(ToolId, ExportKey) ?? new ExportPrefs();
        _newDraft = await State.GetAsync<MermaidDraft>(ToolId, NewDraftKey);
        _list = await Diagrams.ListAsync();

        if (ui.CurrentDiagramId is { } id && await Diagrams.GetAsync(id) is { } row)
        {
            Load(row, await State.GetAsync<MermaidDraft>(ToolId, DraftKey(id)));
            _restored = true;
        }
        else if (ui.CurrentDiagramId is null && _newDraft is { } draft)
        {
            LoadNew(draft.Name, draft.Source, draft.Theme);
            _restored = true;
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new MermaidCallbacks(OnFileLoadedAsync, OnFileRejectedAsync, OnZoomAsync, OnSplitAsync));
            // The drawer is an overlay on narrow windows and starts closed there.
            _narrow = await Js.InitAsync(_callbacks);
            _jsReady = true;
            if (_narrow && _drawerOpen)
            {
                _drawerOpen = false;
                StateHasChanged();
            }

            _fitAfterRender = true;
        }

        if (!_jsReady)
        {
            return;
        }

        if (_open && !_canvasAttached)
        {
            _canvasAttached = true;
            await Js.AttachCanvasAsync();
            await Js.AttachDividerAsync();
            if (!_rendered && _problem is null && _source.Trim().Length > 0)
            {
                await RenderNowAsync(fit: true);
            }
        }
        else if (!_open)
        {
            _canvasAttached = false;
        }

        if (_fitAfterRender && _open)
        {
            _fitAfterRender = false;
            await Js.FitAsync();
        }

        if (_focusName)
        {
            _focusName = false;
            await Js.FocusAsync("#mm-name-input");
        }

        if (_exportOpen && _exportPreviewPending)
        {
            _exportPreviewPending = false;
            await Js.ShowExportPreviewAsync(DialogOptions);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        // Write the working copy now if it is still waiting for the 1 s debounce, so switching tools loses nothing.
        if (await TakeDraftSaveAsync())
        {
            await SaveDraftAsync();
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
            MermaidTool.Save => SaveAsync,
            MermaidTool.Export => OpenExportAsync,
            MermaidTool.Fit => FitAsync,
            MermaidTool.ZoomIn => () => ZoomAsync(1.25),
            MermaidTool.ZoomOut => () => ZoomAsync(0.8),
            MermaidTool.Zoom100 => Zoom100Async,
            MermaidTool.New => NewDiagramAsync,
            MermaidTool.Templates => ToggleMenuAsync,
            MermaidTool.Drawer => ToggleDrawerAsync,
            MermaidTool.Open => Js.OpenFileAsync,
            MermaidTool.Paste => PasteAsync,
            MermaidTool.ExportSvg => () => QuickExportAsync(ExportFormat.Svg, 1),
            MermaidTool.ExportPng1 => () => QuickExportAsync(ExportFormat.Png, 1),
            MermaidTool.ExportPng2 => () => QuickExportAsync(ExportFormat.Png, 2),
            MermaidTool.ExportPdf => () => QuickExportAsync(ExportFormat.Pdf, 1),
            MermaidTool.CopyImage => () => CopyImageAsync(PrefOptions(ExportFormat.Png, _export.Scale)),
            MermaidTool.CopySvg => () => CopySvgAsync(PrefOptions(ExportFormat.Svg, 1)),
            MermaidTool.CopySource => CopySourceAsync,
            MermaidTool.ToggleView => ToggleViewAsync,
            MermaidTool.Theme => () => Js.FocusAsync("#mm-theme"),
            MermaidTool.Delete => DeleteCurrentAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    // ---- opening diagrams -------------------------------------------------------------------------------------

    /// <summary>Everything needed to put the page back as it was (Undo of New, a template, Paste, Open file, Delete).</summary>
    private sealed record Snapshot(bool Open, Guid? Id, string Name, string Source, DiagramTheme Theme, Diagram? Saved, MermaidDraft? NewDraft);

    private Snapshot Take() => new(_open, _id, _name, _source, _theme, _saved?.Clone(), _newDraft);

    private async Task RestoreAsync(Snapshot s)
    {
        await FlushEditorAsync();
        _newDraft = s.NewDraft;
        if (s.NewDraft is { } draft)
        {
            await State.SetAsync(ToolId, NewDraftKey, draft);
        }
        else
        {
            await State.DeleteAsync(ToolId, NewDraftKey);
        }

        if (!s.Open)
        {
            await CloseDocAsync();
            return;
        }

        var sameDoc = _open && s.Id == _id && s.Name == _name;
        (_id, _name, _theme, _saved) = (s.Id, s.Name, s.Theme, s.Saved);
        _source = s.Source;
        if (!sameDoc)
        {
            ResetForNewDoc();
        }

        _open = true;
        ScheduleDraft();
        await SaveUiAsync();
        await RenderNowAsync(fit: !sameDoc);
    }

    private void Load(Diagram row, MermaidDraft? draft)
    {
        (_id, _name, _saved) = (row.Id, row.Name, row.Clone());
        (_source, _theme) = draft is null ? (row.Source, row.Theme) : (draft.Source, draft.Theme);
        _savedAt = null;
        _open = true;
        ResetForNewDoc();
    }

    private void LoadNew(string name, string source, DiagramTheme theme)
    {
        (_id, _name, _saved, _source, _theme) = (null, name, null, source, theme);
        _savedAt = null;
        _open = true;
        ResetForNewDoc();
    }

    // Another document: fresh editor (new undo history), no error, nothing rendered yet; a new diagram fits.
    private void ResetForNewDoc()
    {
        _gen++;
        _problem = null;
        _rendered = false;
        _renderMs = null;
        _cursor = (1, 1);
        _naming = false;
        _nameError = null;
        _fitAfterRender = true;
    }

    internal async Task OpenDiagramAsync(Guid id)
    {
        if (_open && _id == id)
        {
            CloseDrawerIfNarrow();
            return;
        }

        await FlushEditorAsync();
        await SaveDraftNowAsync();
        if (await Diagrams.GetAsync(id) is not { } row)
        {
            Toasts.Show("That diagram no longer exists", icon: "alert-circle");
            await RefreshListAsync();
            return;
        }

        Load(row, await State.GetAsync<MermaidDraft>(ToolId, DraftKey(id)));
        _restored = false;
        CloseDrawerIfNarrow();
        await SaveUiAsync();
        await ClearPreviewAsync();
        await RenderNowAsync(fit: true);
    }

    internal async Task OpenNewDraftAsync()
    {
        if (_newDraft is not { } draft)
        {
            return;
        }

        await FlushEditorAsync();
        await SaveDraftNowAsync();
        LoadNew(draft.Name, draft.Source, draft.Theme);
        CloseDrawerIfNarrow();
        await SaveUiAsync();
        await ClearPreviewAsync();
        await RenderNowAsync(fit: true);
    }

    /// <summary>
    /// Opens a new, unsaved diagram (New, a template on the empty page, a file, Paste, Blank editor). The open one keeps
    /// its working copy; an earlier unsaved new diagram is replaced, and the toast's Undo brings it back.
    /// </summary>
    private async Task OpenNewAsync(string name, string source, string toast, string icon)
    {
        await FlushEditorAsync();
        await SaveDraftNowAsync();
        var before = Take();
        LoadNew(name, source, NewDiagramTheme);
        _restored = false;
        CloseDrawerIfNarrow();
        ScheduleDraft();
        await SaveUiAsync();
        await ClearPreviewAsync();
        await RenderNowAsync(fit: true);
        Toasts.Show(toast, icon: icon, undo: async () =>
        {
            await RestoreAsync(before);
            StateHasChanged();
        });
    }

    private async Task CloseDocAsync()
    {
        _open = false;
        (_id, _name, _source, _saved) = (null, DiagramNames.Untitled, "", null);
        ResetForNewDoc();
        await ClearPreviewAsync();
        await SaveUiAsync();
    }

    private string NextUntitled() =>
        DiagramNames.NextUntitled(_list.Select(d => d.Name).Concat(_newDraft is { } d && _id is not null ? [d.Name] : []));

    internal Task NewDiagramAsync() =>
        OpenNewAsync(NextUntitled(), MermaidSource.Templates[0].Source, $"New diagram {DiagramNames.Display(NextUntitled())}", "plus");

    internal Task BlankEditorAsync() => OpenNewAsync(NextUntitled(), "", "Opened a blank editor", "edit");

    // ---- templates and snippets -------------------------------------------------------------------------------

    internal async Task ToggleMenuAsync()
    {
        _menuOpen = !_menuOpen;
        if (_menuOpen)
        {
            StateHasChanged();
            await Js.FocusAsync("#mm-templates-menu .menu-item");
        }
    }

    private void CloseMenu() => _menuOpen = false;

    private void OnMenuKey(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            _menuOpen = false;
        }
    }

    /// <summary>A template replaces the source of the open diagram, or starts a new diagram on the empty page.</summary>
    internal async Task ApplyTemplateAsync(MermaidTemplate template)
    {
        _menuOpen = false;
        var toast = $"Inserted {template.Title} template";
        if (!_open)
        {
            await OpenNewAsync(NextUntitled(), template.Source, toast, "layers");
            return;
        }

        await FlushEditorAsync();
        var before = _source;
        await SetSourceAsync(template.Source, fit: true);
        Toasts.Show(toast, icon: "layers", undo: async () =>
        {
            await SetSourceAsync(before, fit: true);
            StateHasChanged();
        });
    }

    internal async Task InsertSnippetAsync(MermaidSnippet snippet)
    {
        _menuOpen = false;
        if (!_open || _editor is null)
        {
            return;
        }

        var before = await _editor.FlushAsync();
        var (line, column) = await _editor.GetCursorAsync() ?? MermaidSource.PositionOf(before, before.Length);
        var offset = MermaidSource.OffsetOf(before, line, column);
        var (after, caret) = MermaidSource.InsertSnippet(before, offset, snippet);

        // One undoable edit in the editor at the caret; Ctrl/⌘+Z there undoes it as well as the toast's Undo.
        await _editor.InsertTextAsync(line, column, after.Substring(offset, after.Length - before.Length));
        await _editor.FlushAsync();
        if (_source != after)
        {
            await SetSourceAsync(after, fit: false);
        }

        var (caretLine, caretColumn) = MermaidSource.PositionOf(after, caret);
        await _editor.RevealLineAsync(caretLine, caretColumn);
        Toasts.Show($"Inserted {snippet.Title} snippet", icon: "layers", undo: async () =>
        {
            await SetSourceAsync(before, fit: false);
            StateHasChanged();
        });
    }

    // ---- editing ----------------------------------------------------------------------------------------------

    // The editor's ValueChanged, tied to the document it was created for: an edit reported by an editor that is being
    // replaced (another diagram was opened) is ignored.
    private EventCallback<string> SourceChangedFor(int gen) => EventCallback.Factory.Create<string>(this, text => OnSourceChangedAsync(gen, text));

    private async Task OnSourceChangedAsync(int gen, string text)
    {
        if (gen != _gen || !_open || text == _source)
        {
            return;
        }

        _source = text;
        _restored = false;
        ScheduleDraft();
        await RenderNowAsync();
    }

    private async Task SetSourceAsync(string source, bool fit)
    {
        _source = source;
        _restored = false;
        ScheduleDraft();
        await RenderNowAsync(fit);
    }

    private void OnCursor((int Line, int Column) cursor) => _cursor = cursor;

    /// <summary>Takes an edit still inside the editor's 250 ms debounce, so an action works on what is on screen.</summary>
    private async Task FlushEditorAsync()
    {
        if (_editor is not null && _open)
        {
            await _editor.FlushAsync();
        }
    }

    internal async Task SetThemeAsync(DiagramTheme theme)
    {
        if (theme == _theme)
        {
            return;
        }

        _theme = theme;
        if (!_open)
        {
            return;
        }

        Toasts.Show($"Diagram theme: {MermaidText.Theme(theme)}", icon: "sun", duration: TimeSpan.FromSeconds(2));
        ScheduleDraft();
        await RenderNowAsync();
    }

    // ---- rendering --------------------------------------------------------------------------------------------

    /// <summary>Renders the current source; a parse error keeps the previous diagram on screen. Only the latest render's result counts.</summary>
    private async Task RenderNowAsync(bool fit = false)
    {
        if (!_open || !_jsReady)
        {
            _fitAfterRender |= fit;
            return;
        }

        var seq = ++_renderSeq;
        var (source, theme) = (_source, _theme);
        if (source.Length > MermaidLimits.MaxSourceChars)
        {
            _problem = new MermaidProblem(1, null, MermaidErrors.TooLong);
            _renderBusy = _rendering = false;
            return;
        }

        if (source.Trim().Length == 0)
        {
            _problem = null;
            _renderMs = null;
            _renderBusy = _rendering = false;
            if (_rendered)
            {
                _rendered = false;
                await Js.ClearAsync();
            }

            return;
        }

        _renderBusy = true;
        _ = ShowRenderingLaterAsync(seq);
        var result = await Js.RenderAsync(source, theme);
        if (seq != _renderSeq || _disposed)
        {
            return;
        }

        _renderBusy = _rendering = false;
        if (result is null)
        {
            return;
        }

        if (result.Ok)
        {
            _problem = null;
            _rendered = true;
            _renderMs = result.Ms;
            _size = new DiagramSize(result.Width, result.Height);
            if (fit)
            {
                await Js.FitAsync();
            }
        }
        else
        {
            var error = result.Error ?? new RenderError("Unknown error", null, null);
            _problem = MermaidErrors.Describe(error.Message, source, error.Line, error.Column);
        }

        StateHasChanged();
    }

    // "Rendering…" only for a render that takes longer than 300 ms, so quick ones never flash it.
    private async Task ShowRenderingLaterAsync(int seq)
    {
        await Task.Delay(MermaidLimits.SlowRenderMs);
        await InvokeAsync(() =>
        {
            if (seq == _renderSeq && _renderBusy && !_disposed)
            {
                _rendering = true;
                StateHasChanged();
            }
        });
    }

    private async Task ClearPreviewAsync()
    {
        _rendered = false;
        if (_jsReady)
        {
            await Js.ClearAsync();
        }
    }

    // The squiggle: at the column when known (an unclosed node's column is just past the line, so mark its last
    // character), else the whole line.
    private EditorMarker MarkerFor(MermaidProblem p)
    {
        var length = MermaidSource.LineText(_source, p.Line).Length;
        if (p.Column is { } c)
        {
            var start = Math.Max(1, Math.Min(c, length));
            return new EditorMarker(p.Line, start, p.Message, MarkerSeverity.Error, EndColumn: Math.Max(start + 1, c), Inline: p.Inline);
        }

        return new EditorMarker(p.Line, 1, p.Message, MarkerSeverity.Error, EndColumn: Math.Max(2, length + 1), Inline: p.Inline);
    }

    internal async Task GoToErrorAsync()
    {
        if (_problem is { } p && _editor is not null)
        {
            if (_tab == PreviewTab)
            {
                await SetTabAsync(SourceTab);
            }

            await _editor.RevealLineAsync(p.Line, p.Column ?? 1);
            await _editor.FocusAsync();
        }
    }

    // ---- pan and zoom -----------------------------------------------------------------------------------------

    internal async Task ZoomAsync(double factor)
    {
        if (_open)
        {
            await Js.ZoomByAsync(factor);
        }
    }

    internal async Task Zoom100Async()
    {
        if (_open)
        {
            await Js.ZoomResetAsync();
        }
    }

    internal async Task FitAsync()
    {
        if (_open)
        {
            await Js.FitAsync();
        }
    }

    private Task OnZoomAsync(double zoom) => InvokeAsync(() =>
    {
        _zoom = zoom;
        StateHasChanged();
    });

    // ---- layout -----------------------------------------------------------------------------------------------

    internal async Task ToggleDrawerAsync()
    {
        _drawerOpen = !_drawerOpen;
        if (!_narrow)
        {
            await SaveUiAsync();
        }
    }

    private void CloseDrawerIfNarrow()
    {
        if (_narrow)
        {
            _drawerOpen = false;
        }
    }

    /// <summary>← / → on the focused divider: 5 % per press, within 20 %–75 %.</summary>
    internal async Task OnDividerKeyAsync(KeyboardEventArgs e)
    {
        var step = e.Key switch
        {
            "ArrowLeft" => -MermaidLimits.SplitStep,
            "ArrowRight" => MermaidLimits.SplitStep,
            _ => 0,
        };
        if (step != 0)
        {
            await SetSplitAsync(_split + step);
        }
    }

    private Task OnSplitAsync(double percent) => InvokeAsync(async () =>
    {
        await SetSplitAsync(percent);
        StateHasChanged();
    });

    private async Task SetSplitAsync(double percent)
    {
        var split = MermaidLimits.ClampSplit(percent);
        if (Math.Abs(split - _split) < 0.05)
        {
            return;
        }

        _split = split;
        await SaveUiAsync();
    }

    internal async Task SetTabAsync(string tab)
    {
        _tab = tab;
        await SaveUiAsync();
        if (tab == PreviewTab)
        {
            _fitAfterRender = true;
        }
    }

    /// <summary>Mod+Shift+P: Source / Preview on narrow windows; wide windows show both anyway.</summary>
    internal async Task ToggleViewAsync()
    {
        if (!_open)
        {
            return;
        }

        if (_jsReady && !await Js.IsNarrowAsync())
        {
            Toasts.Show("Source and preview are side by side at this width", icon: "columns");
            return;
        }

        await SetTabAsync(_tab == SourceTab ? PreviewTab : SourceTab);
    }

    // ---- save, switch, delete ---------------------------------------------------------------------------------

    /// <summary>Mod+S. A diagram that was never saved first asks for its name in the toolbar (Enter saves, Esc cancels).</summary>
    internal async Task SaveAsync()
    {
        if (!_open)
        {
            Toasts.Show("Nothing to save — open or start a diagram first", icon: "info");
            return;
        }

        await FlushEditorAsync();
        if (_id is not null)
        {
            await PersistAsync();
            return;
        }

        if (_naming)
        {
            await CommitNameAsync();
            return;
        }

        _naming = true;
        _nameInput = _name;
        _nameError = null;
        _focusName = true;
    }

    private async Task OnNameKeyAsync(KeyboardEventArgs e)
    {
        if (e.Key == "Enter")
        {
            await CommitNameAsync();
        }
        else if (e.Key == "Escape")
        {
            _naming = false;
            _nameError = null;
        }
    }

    private async Task CommitNameAsync()
    {
        var result = DiagramNames.Validate(_nameInput, _list.Select(d => d.Name));
        if (result is not NameResult.Ok ok)
        {
            _nameError = DiagramNames.Problem(result);
            return;
        }

        _name = ok.Name;
        await PersistAsync();
    }

    private async Task PersistAsync()
    {
        var diagram = _saved?.Clone() ?? new Diagram { Name = _name, Source = _source };
        (diagram.Name, diagram.Source, diagram.Theme) = (_name, _source, _theme);
        var wasNew = _id is null;
        if (await Diagrams.SaveAsync(diagram) == DiagramSaveResult.NameTaken)
        {
            var message = DiagramNames.Problem(new NameResult.Taken(_name))!;
            if (_naming)
            {
                _nameError = message;
            }
            else
            {
                Toasts.Show(message, icon: "alert-circle");
            }

            return;
        }

        await CancelDraftSaveAsync();
        _id = diagram.Id;
        _saved = diagram.Clone();
        _savedAt = diagram.UpdatedUtc;
        _naming = false;
        _nameError = null;
        _restored = false;
        await State.DeleteAsync(ToolId, DraftKey(diagram.Id));
        if (wasNew)
        {
            await State.DeleteAsync(ToolId, NewDraftKey);
            _newDraft = null;
        }

        _draftIds.Remove(diagram.Id);
        await RefreshListAsync();
        await SaveUiAsync();
        Toasts.Show($"Saved {DiagramNames.Display(_name)}", icon: "save");
    }

    internal async Task DeleteCurrentAsync()
    {
        if (!_open)
        {
            Toasts.Show("No diagram open", icon: "info");
            return;
        }

        if (_id is { } id)
        {
            await DeleteAsync(id);
            return;
        }

        // A diagram that was never saved: discard its working copy, with Undo.
        await FlushEditorAsync();
        var before = Take();
        var name = _name;
        await CancelDraftSaveAsync();
        await State.DeleteAsync(ToolId, NewDraftKey);
        _newDraft = null;
        await CloseDocAsync();
        Toasts.Show($"Deleted {DiagramNames.Display(name)}", icon: "trash", undo: async () =>
        {
            await RestoreAsync(before with { NewDraft = new MermaidDraft(before.Name, before.Source, before.Theme) });
            StateHasChanged();
        });
    }

    /// <summary>Deletes a saved diagram; the toast's Undo (5 s) puts the same row back. The next diagram in the list opens.</summary>
    internal async Task DeleteAsync(Guid id)
    {
        if (await Diagrams.GetAsync(id) is not { } row)
        {
            await RefreshListAsync();
            return;
        }

        var wasCurrent = _open && _id == id;
        if (wasCurrent)
        {
            await FlushEditorAsync();
            await CancelDraftSaveAsync();
        }

        var draft = wasCurrent ? (IsDirty ? new MermaidDraft(_name, _source, _theme) : null) : await State.GetAsync<MermaidDraft>(ToolId, DraftKey(id));
        var index = _list.ToList().FindIndex(d => d.Id == id);
        await Diagrams.DeleteAsync(id);
        await State.DeleteAsync(ToolId, DraftKey(id));
        _draftIds.Remove(id);
        await RefreshListAsync();

        if (wasCurrent)
        {
            if (_list.Count > 0)
            {
                var next = _list[Math.Clamp(index, 0, _list.Count - 1)];
                Load((await Diagrams.GetAsync(next.Id))!, await State.GetAsync<MermaidDraft>(ToolId, DraftKey(next.Id)));
                await ClearPreviewAsync();
                await RenderNowAsync(fit: true);
            }
            else
            {
                await CloseDocAsync();
            }
        }

        await SaveUiAsync();
        Toasts.Show($"Deleted {DiagramNames.Display(row.Name)}", icon: "trash", undo: async () =>
        {
            if (await Diagrams.RestoreAsync(row) == DiagramSaveResult.NameTaken)
            {
                Toasts.Show($"Couldn’t restore {DiagramNames.Display(row.Name)}: another diagram has that name now", icon: "alert-circle");
                return;
            }

            if (draft is not null)
            {
                await State.SetAsync(ToolId, DraftKey(id), draft);
                _draftIds.Add(id);
            }

            await RefreshListAsync();
            if (wasCurrent)
            {
                await OpenDiagramAsync(id);
            }

            await SaveUiAsync();
            StateHasChanged();
        });
    }

    private async Task RefreshListAsync() => _list = await Diagrams.ListAsync();

    // ---- files, paste, copy -----------------------------------------------------------------------------------

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            Toasts.Show($"Clipboard access was blocked — press {new KeyChord("Mod+V").ToDisplayString(KeyPlatform.Windows)} (⌘V on macOS) in the editor instead",
                icon: "info", duration: TimeSpan.FromSeconds(7));
            if (!_open)
            {
                await BlankEditorAsync();
            }

            await FocusEditorSoonAsync();
            return;
        }

        var text = await Js.TakeTextAsync();
        var lines = MermaidSource.LineCount(text);
        var toast = $"Pasted {lines.ToString(CultureInfo.InvariantCulture)} {(lines == 1 ? "line" : "lines")} from the clipboard";
        if (!_open)
        {
            await OpenNewAsync(NextUntitled(), text, toast, "clipboard");
            return;
        }

        await FlushEditorAsync();
        var before = _source;
        await SetSourceAsync(text, fit: true);
        Toasts.Show(toast, icon: "clipboard", undo: async () =>
        {
            await SetSourceAsync(before, fit: true);
            StateHasChanged();
        });
    }

    // The editor is created after the next render; give it a moment before moving the focus into it.
    private async Task FocusEditorSoonAsync()
    {
        for (var i = 0; i < 10 && _editor is null; i++)
        {
            await Task.Delay(50);
        }

        await Task.Delay(100);
        if (_editor is not null)
        {
            await _editor.FocusAsync();
        }
    }

    private Task OnFileLoadedAsync(string name, long size) => InvokeAsync(async () =>
    {
        var text = await Js.TakeTextAsync();
        var lower = name.ToLowerInvariant();
        if (lower.EndsWith(".md", StringComparison.Ordinal) || lower.EndsWith(".markdown", StringComparison.Ordinal))
        {
            var blocks = MermaidSource.ExtractFromMarkdown(text).Blocks;
            switch (blocks.Count)
            {
                case 0:
                    Toasts.Show($"No ```mermaid block found in {name}", icon: "alert-circle");
                    break;
                case 1:
                    await OpenFileTextAsync(name, blocks[0].Source);
                    break;
                default:
                    _mdPick = (name, blocks);
                    break;
            }
        }
        else
        {
            await OpenFileTextAsync(name, text.ReplaceLineEndings("\n"));
        }

        StateHasChanged();
    });

    private Task OpenFileTextAsync(string fileName, string source) =>
        OpenNewAsync(DiagramNames.FromFileName(fileName), source, $"Opened {fileName}", "file");

    internal async Task PickBlockAsync(int index)
    {
        if (_mdPick is not { } pick)
        {
            return;
        }

        _mdPick = null;
        await OpenFileTextAsync(pick.FileName, pick.Blocks[index].Source);
    }

    private Task OnFileRejectedAsync(string message) => InvokeAsync(() =>
    {
        Toasts.Show(message, icon: "alert-circle");
        StateHasChanged();
    });

    internal async Task CopySourceAsync()
    {
        if (!_open)
        {
            Toasts.Show("No diagram open", icon: "info");
            return;
        }

        await FlushEditorAsync();
        Toasts.Show(await Js.CopyTextAsync(_source) ? MermaidText.CopiedSource(_source) : "The browser blocked clipboard access",
            icon: "copy");
    }

    internal async Task CopyImageAsync(ExportOptions options)
    {
        if (!CanExport())
        {
            return;
        }

        Toasts.Show(await Js.CopyPngAsync(options) ? "Copied diagram as PNG" : "Couldn’t copy the image here — use Export PNG instead",
            icon: "copy");
    }

    internal async Task CopySvgAsync(ExportOptions options)
    {
        if (!CanExport())
        {
            return;
        }

        var bytes = await Js.CopySvgAsync(options);
        Toasts.Show(bytes >= 0 ? MermaidText.CopiedSvg(bytes) : "The browser blocked clipboard access", icon: "copy");
    }

    // ---- export -----------------------------------------------------------------------------------------------

    private bool CanExport()
    {
        if (_open && _rendered)
        {
            return true;
        }

        Toasts.Show(_open ? "Nothing to export yet — the diagram has not rendered" : "No diagram open", icon: "info");
        return false;
    }

    private ExportOptions PrefOptions(ExportFormat format, int scale) =>
        new(format, scale, _export.Transparent, _export.Theme, DiagramNames.ExportFileName(_name, format, scale));

    internal async Task OpenExportAsync()
    {
        await FlushEditorAsync();
        if (!CanExport())
        {
            return;
        }

        _size = await Js.SizeAsync() ?? _size;
        _exportName = DiagramNames.ExportStem(_name, _export.Format, _export.Scale);
        _exportNameEdited = false;
        _exportOpen = true;
        _exportPreviewPending = true;
    }

    private void CloseExport() => _exportOpen = false;

    private void OnDialogKey(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            _exportOpen = false;
            _mdPick = null;
        }
    }

    internal async Task SetExportAsync(ExportPrefs prefs)
    {
        var previewChanged = prefs.Transparent != _export.Transparent || prefs.Theme != _export.Theme;
        _export = prefs;
        if (!_exportNameEdited)
        {
            _exportName = DiagramNames.ExportStem(_name, prefs.Format, prefs.Scale);
        }

        _exportPreviewPending |= previewChanged;
        await State.SetAsync(ToolId, ExportKey, _export);
    }

    internal async Task ExportFromDialogAsync()
    {
        var options = DialogOptions;
        _exportOpen = false;
        await State.SetAsync(ToolId, ExportKey, _export);
        await RunExportAsync(options);
    }

    /// <summary>The palette's one-shot exports: the last dialog choices for theme and background, the default file name.</summary>
    internal async Task QuickExportAsync(ExportFormat format, int scale)
    {
        await FlushEditorAsync();
        if (CanExport())
        {
            await RunExportAsync(PrefOptions(format, scale));
        }
    }

    private async Task RunExportAsync(ExportOptions options)
    {
        var outcome = await Js.ExportAsync(options, preferPicker: App.Channel == AppChannel.Desktop);
        switch (outcome?.Outcome)
        {
            case "saved" or "downloaded":
                var message = MermaidText.Exported(options.FileName, options.Format, outcome.Width, outcome.Height);
                Toasts.Show(outcome.Reduced is { } reduced ? $"{message} · {MermaidText.Reduced(reduced)}" : message, icon: "download");
                break;
            case "failed":
                Toasts.Show($"Export failed: {outcome.Message}", icon: "alert-circle");
                break;
        }
    }

    // ---- persistence ------------------------------------------------------------------------------------------

    private async Task SaveUiAsync()
    {
        if (_disposed)
        {
            return;
        }

        await State.SetAsync(ToolId, UiKey, new MermaidUi(_open ? _id : null, _split, _narrow ? true : _drawerOpen, _tab, [.. _draftIds]));
    }

    // The working copy is written 1 s after the last change; a newer change restarts the wait.
    private void ScheduleDraft()
    {
        _draftSave?.Cancel();
        _draftSave?.Dispose();
        var cts = _draftSave = new CancellationTokenSource();
        _ = InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(MermaidLimits.DraftDelay, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (ReferenceEquals(_draftSave, cts))
            {
                _draftSave = null;
            }

            await SaveDraftAsync();
            // The drawer's dot depends on it; bUnit's WaitForAssertion also only re-checks after a render.
            StateHasChanged();
        });
    }

    private async Task CancelDraftSaveAsync() => await TakeDraftSaveAsync();

    /// <summary>Cancels the pending debounced draft save, if any; true when there was one.</summary>
    // DEV NOTE: the field is cleared *before* the await. While CancelAsync runs, the debounce task can finish and set
    // _draftSave = null itself (ScheduleDraft), so reading the field again after the await threw a
    // NullReferenceException under load. Same rule as in Go: copy the shared pointer into a local, then work on that.
    private async Task<bool> TakeDraftSaveAsync()
    {
        var cts = _draftSave;
        if (cts is null)
        {
            return false;
        }

        _draftSave = null;
        await cts.CancelAsync();
        cts.Dispose();
        return true;
    }

    private async Task SaveDraftNowAsync()
    {
        if (await TakeDraftSaveAsync())
        {
            await SaveDraftAsync();
        }
    }

    // A dirty diagram's working copy goes to draft:<id> (or draft:new); a clean one's is removed.
    private async Task SaveDraftAsync()
    {
        if (!_open)
        {
            return;
        }

        var key = DraftKey(_id);
        if (IsDirty)
        {
            var draft = new MermaidDraft(_name, _source, _theme);
            await State.SetAsync(ToolId, key, draft);
            if (_id is { } id)
            {
                _draftIds.Add(id);
            }
            else
            {
                _newDraft = draft;
            }
        }
        else
        {
            await State.DeleteAsync(ToolId, key);
            if (_id is { } id)
            {
                _draftIds.Remove(id);
            }
        }

        await SaveUiAsync();
    }

    // ---- view helpers -----------------------------------------------------------------------------------------

    private string Tip(string label, KeyChord keys) => $"{label}  ({keys.ToDisplayString(Platform)})";

    private static string KindIcon(DiagramKind kind) => kind switch
    {
        DiagramKind.Sequence => "swap",
        DiagramKind.Class => "braces",
        DiagramKind.EntityRelationship => "database",
        DiagramKind.State => "circle-dot",
        DiagramKind.Gantt => "calendar",
        _ => "mermaid",
    };

    private static string SnippetIcon(string id) => id switch
    {
        "decision" => "{ }",
        "subgraph" => "[ ]",
        _ => "#",
    };

    private static string ShortTitle(MermaidTemplate template) => template.Id == "er" ? "ER" : template.Title;

    private static string FirstLineOf(string source) => MermaidSource.Header(source) is { Keyword: not null } h ? MermaidSource.LineText(source, h.Line).Trim() : "";
}
