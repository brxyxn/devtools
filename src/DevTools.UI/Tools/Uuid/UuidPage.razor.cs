using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.Core.Uuid;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Uuid;

/// <summary>
/// The UUID Generator page: a generated list on the left (formatted live), a decoder on the right. Options, the list
/// and the decode input are saved 500 ms after a change. Layout in UuidPage.razor; everything it does is here.
/// </summary>
public sealed partial class UuidPage : IAsyncDisposable
{
    public const string ToolId = "uuid";
    public const string RestoredText = "Restored from last session";
    public const string ClipboardBlocked = "Clipboard access was blocked — press Ctrl+V (⌘V on macOS) in the field instead";

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    private static readonly IReadOnlyList<(UuidWrap, string)> _wraps =
    [
        (UuidWrap.None, "none"),
        (UuidWrap.Braces, "{ }"),
        (UuidWrap.Quoted, "\"…\""),
        (UuidWrap.GuidParse, "Guid.Parse"),
    ];

    private static readonly IReadOnlyList<SelectOption<CopySeparator>> _separators =
    [
        new(CopySeparator.NewLine, "New line"),
        new(CopySeparator.Comma, "Comma"),
        new(CopySeparator.CommaQuoted, "Comma + quotes"),
        new(CopySeparator.JsonArray, "JSON array"),
    ];

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;
    [Inject] private TimeProvider Clock { get; set; } = default!;
    [Inject] private UuidInterop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private DotNetObjectReference<UuidCallbacks>? _callbacks;
    private ElementReference _decodeInput;

    // ---- options (saved) ------------------------------------------------------------------------------------

    private UuidVersion _version = UuidVersion.V7;
    private string _countText = UuidOptions.DefaultCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private int _count = UuidOptions.DefaultCount; // the last valid count
    private UuidFormat _format = new();
    private CopySeparator _separator = CopySeparator.NewLine;

    // ---- list and decode (saved) ----------------------------------------------------------------------------

    private Row[] _list = [];
    private UuidVersion _listVersion = UuidVersion.V7; // what _list was generated as
    private string _decodeText = "";
    private UuidDecodeResult? _decode; // null while the field is empty
    private (string Name, BulkValidation Result)? _bulk;
    private string? _restoredNote;

    private CancellationTokenSource? _save;

    /// <summary>One list row: its 0-based position and value. The format is applied when the row renders.</summary>
    private sealed record Row(int Index, Guid Value);

    private bool CountValid => TryCount(_countText, out _);

    private KeyPlatform Platform => Shell.Platform;

    private static bool TryCount(string text, out int count) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out count)
        && count is >= UuidGenerator.MinCount and <= UuidGenerator.MaxCount;

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();
        var restored = false;

        if (await State.GetAsync<UuidOptions>(ToolId, "options") is { } saved)
        {
            (_version, _count, _format, _separator) = (saved.VersionValue, saved.CountValue, saved.FormatValue, saved.SeparatorValue);
            _countText = _count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            restored = true;
        }

        if (await State.GetAsync<string[]>(ToolId, "list") is { Length: > 0 } list)
        {
            var values = new List<Guid>(list.Length);
            foreach (var s in list.Take(UuidGenerator.MaxCount))
            {
                if (Guid.TryParse(s, out var g))
                {
                    values.Add(g);
                }
            }

            SetList(values, _version);
            restored = true;
        }

        if (await State.GetAsync<string>(ToolId, "decodeInput") is { Length: > 0 } decodeInput)
        {
            _decodeText = decodeInput;
            Decode();
            restored = true;
        }

        _restoredNote = restored ? RestoredText : null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new UuidCallbacks(OnFileDroppedAsync, OnFileRejectedAsync));
            await Js.InitAsync(_callbacks);
        }
    }

    public async ValueTask DisposeAsync()
    {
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

    // ---- generating -----------------------------------------------------------------------------------------

    private bool Regenerate()
    {
        if (!TryCount(_countText, out var count))
        {
            return false;
        }

        _count = count;
        if (UuidGenerator.Generate(_version, count, Clock) is not GenerateResult.Ok ok)
        {
            return false;
        }

        SetList(ok.Values, _version);
        _restoredNote = null;
        ScheduleSave();
        return true;
    }

    private void SetList(IReadOnlyList<Guid> values, UuidVersion version)
    {
        var rows = new Row[values.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = new Row(i, values[i]);
        }

        (_list, _listVersion) = (rows, version);
    }

    internal Task GenerateAsync()
    {
        if (Regenerate())
        {
            Toasts.Show($"Generated {UuidText.Uuids(_list.Length)}", icon: "refresh");
        }
        else
        {
            Toasts.Show(UuidText.CountError, icon: "alert-circle");
        }

        return Task.CompletedTask;
    }

    internal Task GenerateOneAsync()
    {
        _countText = "1";
        return GenerateAsync();
    }

    internal Task SetVersionAsync(UuidVersion version)
    {
        if (_version == version)
        {
            return Task.CompletedTask;
        }

        _version = version;
        if (!Regenerate())
        {
            ScheduleSave(); // the count is invalid: keep the list, remember the version
        }

        return Task.CompletedTask;
    }

    // Typing in Count only validates; the list is regenerated when the value is committed (Enter, blur, spinner).
    private void OnCountInput(ChangeEventArgs e) => _countText = e.Value?.ToString()?.Trim() ?? "";

    internal Task OnCountChangedAsync(ChangeEventArgs e)
    {
        OnCountInput(e);
        if (TryCount(_countText, out var count) && (count != _list.Length || _list.Length == 0))
        {
            Regenerate();
        }

        return Task.CompletedTask;
    }

    // ---- format ---------------------------------------------------------------------------------------------

    internal void SetUpper(bool upper) => SetFormat(_format with { Upper = upper });

    internal void SetWrap(UuidWrap wrap) => SetFormat(_format with { Wrap = wrap });

    internal void ToggleHyphens() => SetFormat(_format with { Hyphens = !_format.Hyphens });

    internal void SetSeparator(CopySeparator separator)
    {
        _separator = separator;
        ScheduleSave();
    }

    // Formatting applies live: the rows re-render with the new format; nothing is regenerated.
    private void SetFormat(UuidFormat format)
    {
        _format = format;
        ScheduleSave();
        StateHasChanged();
    }

    // ---- outputs --------------------------------------------------------------------------------------------

    private IEnumerable<Guid> Values => _list.Select(r => r.Value);

    internal async Task CopyAllAsync()
    {
        if (_list.Length == 0)
        {
            Toasts.Show("No UUIDs to copy — generate some first", icon: "info");
            return;
        }

        var text = UuidFormatter.Join(Values, _format, _separator);
        await CopyTextAsync(text, UuidText.CopiedAll(_list.Length, _separator));
    }

    internal async Task CopyFirstAsync()
    {
        if (_list.Length == 0)
        {
            Toasts.Show("No UUIDs to copy — generate some first", icon: "info");
            return;
        }

        await CopyTextAsync(UuidFormatter.Format(_list[0].Value, _format), "Copied 1 UUID");
    }

    internal async Task CopyRowAsync(Guid value)
    {
        var text = UuidFormatter.Format(value, _format);
        await CopyTextAsync(text, $"Copied {text}");
    }

    private async Task CopyTextAsync(string text, string done) =>
        Toasts.Show(await Js.CopyTextAsync(text) ? done : "The browser blocked clipboard access", icon: "copy");

    internal async Task DownloadAsync()
    {
        if (_list.Length == 0)
        {
            Toasts.Show("No UUIDs to download — generate some first", icon: "info");
            return;
        }

        var name = UuidFormatter.FileName(_listVersion, _list.Length);
        var text = UuidFormatter.Join(Values, _format, _separator);
        // The desktop window asks where to save (when its webview can); a browser tab downloads as usual.
        var outcome = await Js.DownloadAsync(name, text, preferDialog: App.Channel == AppChannel.Desktop);
        if (outcome != UuidSaveOutcome.Cancelled)
        {
            Toasts.Show($"Saved {name}", icon: "download");
        }
    }

    internal Task ClearAsync()
    {
        if (_list.Length == 0)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return Task.CompletedTask;
        }

        var before = (_list, _listVersion);
        _list = [];
        _restoredNote = null;
        ScheduleSave();
        Toasts.Show("List cleared", icon: "trash", undo: () =>
        {
            (_list, _listVersion) = before;
            ScheduleSave();
            StateHasChanged();
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    // ---- decode ---------------------------------------------------------------------------------------------

    private void OnDecodeInput(ChangeEventArgs e)
    {
        _decodeText = e.Value?.ToString() ?? "";
        _bulk = null;
        Decode();
        ScheduleSave();
    }

    private void Decode() => _decode = _decodeText.Trim().Length == 0 ? null : UuidDecoder.Decode(_decodeText);

    internal async Task DecodeClipboardAsync()
    {
        var text = await Js.ReadClipboardAsync();
        if (text is null)
        {
            Toasts.Show(ClipboardBlocked, icon: "info", duration: TimeSpan.FromSeconds(7));
            await FocusDecodeAsync();
            return;
        }

        if (text.Trim().Length == 0)
        {
            Toasts.Show("The clipboard has no text", icon: "info");
            return;
        }

        // A copied list: decode its first line.
        _decodeText = text.Trim().Split('\n')[0].Trim();
        _bulk = null;
        Decode();
        ScheduleSave();
    }

    private async Task FocusDecodeAsync()
    {
        try
        {
            await _decodeInput.FocusAsync();
        }
        catch (InvalidOperationException)
        {
            // Not rendered yet (prerendering).
        }
    }

    /// <summary>The trimmed input split into runs, the characters an error points at marked bad.</summary>
    private IEnumerable<(string Text, bool Bad)> Echo(UuidDecodeResult.Invalid invalid)
    {
        var text = _decodeText.Trim();
        var bad = invalid.Problems.Where(p => p.Position is not null).Select(p => p.Position!.Value - 1).ToHashSet();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !bad.Contains(i))
            {
                continue;
            }

            if (i > start)
            {
                yield return (text[start..i], false);
            }

            if (i < text.Length)
            {
                yield return (text[i].ToString(), true);
            }

            start = i + 1;
        }
    }

    // ---- validate many --------------------------------------------------------------------------------------

    private Task OnFileDroppedAsync(string name, long size) => InvokeAsync(async () =>
    {
        var text = await Js.TakeFileTextAsync();
        var csv = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        // DEV NOTE: Task.Run moves the CPU work (140,000 lines) to the thread pool — like `go validate(...)` plus a
        // channel for the result — so the circuit keeps rendering meanwhile.
        var result = await Task.Run(() => UuidDecoder.ValidateMany(text, csv));
        _bulk = (name, result);
        Toasts.Show($"Validated {name}: {UuidText.BulkSummary(result)}", icon: "file");
        StateHasChanged();
    });

    private Task OnFileRejectedAsync(string name, long size, string reason) => InvokeAsync(() =>
    {
        Toasts.Show(reason == "size"
                ? $"{name} is larger than 5 MB — split it to validate it"
                : $"{name} is not a .txt or .csv — drop a list of UUIDs, one per line or cell",
            icon: "alert-circle", duration: TimeSpan.FromSeconds(7));
        StateHasChanged();
    });

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            UuidTool.Generate => GenerateAsync,
            UuidTool.CopyAll => CopyAllAsync,
            UuidTool.CopyFirst => CopyFirstAsync,
            UuidTool.UseV4 => () => SetVersionAsync(UuidVersion.V4),
            UuidTool.UseV7 => () => SetVersionAsync(UuidVersion.V7),
            UuidTool.ToggleUpper => () =>
            {
                SetUpper(!_format.Upper);
                return Task.CompletedTask;
            }
            ,
            UuidTool.ToggleHyphens => () =>
            {
                ToggleHyphens();
                return Task.CompletedTask;
            }
            ,
            UuidTool.Download => DownloadAsync,
            UuidTool.DecodeClipboard => DecodeClipboardAsync,
            UuidTool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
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

            StateHasChanged(); // lets bUnit's WaitForAssertion see the save; nothing visible changes
        });
    }

    private async Task SaveAsync()
    {
        await State.SetAsync(ToolId, "options", UuidOptions.From(_version, _count, _format, _separator));
        // The list is stored as "D" strings (~370 KB for 10,000), so the same list is shown after a restart.
        await State.SetAsync(ToolId, "list", _list.Select(r => r.Value.ToString("D")).ToArray());
        var decode = _decodeText.Length <= UuidLimits.MaxDecodeInputChars ? _decodeText : _decodeText[..UuidLimits.MaxDecodeInputChars];
        await State.SetAsync(ToolId, "decodeInput", decode);
    }
}
