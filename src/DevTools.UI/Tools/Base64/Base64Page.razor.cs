using System.Text;
using DevTools.Core.Base64;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Base64;

/// <summary>
/// The Base64 page: input on the left (an editor, or a file card while encoding a file), the result on the right
/// (Base64 text, or the decoded text / preview / hex). It converts 250 ms after typing stops and at once on any option
/// change. Layout in Base64Page.razor; everything it does is here.
/// </summary>
public sealed partial class Base64Page : IAsyncDisposable
{
    public const string ToolId = "base64";
    public const string PastedName = "Pasted text";
    public const string RestoredText = "Restored from last session";

    /// <summary>Pause after the last keystroke before converting.</summary>
    public const int DebounceMs = 250;

    // Base64 of the largest file (50 MB) is about 67 M characters; anything longer is not converted.
    private const int MaxTextChars = 70 * 1024 * 1024;

    private static readonly TimeSpan _saveDelay = TimeSpan.FromMilliseconds(500);

    private static readonly IReadOnlyList<SelectOption<TextEncodingKind>> _encodings =
    [
        new(TextEncodingKind.Utf8, "UTF-8"),
        new(TextEncodingKind.Utf16Le, "UTF-16 LE"),
        new(TextEncodingKind.Latin1, "Latin-1"),
    ];

    [Inject] private ToolRegistry Registry { get; set; } = default!;
    [Inject] private IToolStateStore State { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private ShellState Shell { get; set; } = default!;
    [Inject] private AppInfo App { get; set; } = default!;
    [Inject] private Base64Interop Js { get; set; } = default!;

    private IToolModule _tool = default!;
    private IReadOnlyList<PageAction> _actions = [];
    private CodeEditor? _editor;
    private DotNetObjectReference<Base64Callbacks>? _callbacks;

    // ---- options (saved) ------------------------------------------------------------------------------------

    private Base64Mode _mode = Base64Mode.Encode;
    private Base64Kind _kind = Base64Kind.Text;
    private bool _base64Url;
    private TextEncodingKind _encoding = TextEncodingKind.Utf8;
    private bool _wrap76;
    private OutputView _view = OutputView.Preview;
    private string _fileName = Base64Options.DefaultFileName;

    // ---- input ----------------------------------------------------------------------------------------------

    private string _text = "";
    private string? _sourceName;   // file name; null shows "Pasted text"
    private string? _provenance;   // "dropped file", "from clipboard" …
    private LoadedFile? _file;     // the bytes being encoded (Encode · File/Image)
    private bool _ignoreInvalid;   // "Ignore invalid characters" was chosen for this input
    private bool _modeChosen;      // the user picked the direction on the empty page: the first input must not change it
    private bool _kindAuto = true; // Decode: the kind follows what the bytes are, until the user picks one
    private (string Head, int HiddenLines)? _fold; // a long Base64 input shown as its first lines only

    // ---- result ---------------------------------------------------------------------------------------------

    private ConvertResult _result = ConvertResult.Empty;
    private ConvertRequest? _resultFor; // what _result was computed from
    private string _outputText = "";    // what the output editor shows (may be cut)
    private bool _outputCut;
    private string? _hex;
    private string? _decodedText;
    private bool _decodedTextCut;
    private IReadOnlyList<EditorMarker> _markers = [];
    private IReadOnlyList<EditorHighlight> _highlights = [];
    private (int Line, int Column) _cursor = (1, 1);
    private string? _restoredNote;
    private string? _tooLarge;
    private bool _loaded;
    private bool _jsReady;

    // Whether the browser shows a PDF in a frame; null until base64.js has said so (after the first render).
    // DEV NOTE: bool? is a nullable value type — the *bool of Go, or boolean | undefined in TypeScript — used here
    // for "not known yet", so the page says "Preparing preview…" instead of guessing either way.
    private bool? _pdfViewer;

    // The decoded bytes the browser currently holds as a Blob (for the preview, Download and Copy image).
    private byte[]? _blobBytes;
    private string? _blobUrl;

    private CancellationTokenSource? _run;
    private CancellationTokenSource? _save;

    /// <summary>A file opened or dropped for encoding.</summary>
    private sealed record LoadedFile(string Name, byte[] Bytes, string MimeType, string? Url);

    private bool IsEmpty => _text.Length == 0 && _file is null;

    /// <summary>The input pane shows the file card instead of the editor.</summary>
    private bool ShowsFile => _mode == Base64Mode.Encode && _kind != Base64Kind.Text && !IsEmpty;

    private string EditorValue => _fold?.Head ?? _text;

    private KeyPlatform Platform => Shell.Platform;

    private ConvertResult.Decoded? Decoded => _result as ConvertResult.Decoded;

    // ---- lifecycle ------------------------------------------------------------------------------------------

    protected override async Task OnInitializedAsync()
    {
        _tool = Registry.Tools.First(t => t.Id == ToolId);
        _actions = BuildActions();

        if (await State.GetAsync<Base64Options>(ToolId, "options") is { } saved)
        {
            (_mode, _kind, _base64Url, _encoding) = (saved.ModeValue, saved.KindValue, saved.Base64Url, saved.TextEncodingValue);
            (_wrap76, _view, _fileName) = (saved.Wrap76, saved.OutputViewValue, CleanFileName(saved.FileName));
        }

        if (await State.GetAsync<Base64Input>(ToolId, "input") is { } input)
        {
            if (input.Text.Length > 0)
            {
                (_text, _sourceName) = (input.Text, input.SourceName);
                _restoredNote = RestoredText;
                _fold = _mode == Base64Mode.Decode ? Base64Text.Fold(_text) : null;
                await RunAsync();
            }
            else if (input.SkippedBytes > 0)
            {
                _restoredNote = Base64Text.RestoredWithoutInput(input.SkippedBytes);
            }
        }

        _loaded = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(new Base64Callbacks(OnFileLoadedAsync, OnFileRejectedAsync));
            _pdfViewer = await Js.InitAsync(_callbacks);
            _jsReady = true;
            if (_pdfViewer == false && Decoded is { Sniff.IsPdf: true })
            {
                StateHasChanged(); // "Preparing preview…" becomes "No preview"
            }
        }

        // DEV NOTE: JS interop is only possible after the first render in the browser (never while prerendering), so
        // the preview's bytes are sent from here — the same reason a React component touches the DOM in useEffect.
        if (_jsReady && PreviewBytes is { } bytes && !ReferenceEquals(bytes, _blobBytes))
        {
            await SendBlobAsync(Decoded!);
            StateHasChanged();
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

    // ---- converting -----------------------------------------------------------------------------------------

    // The user replaced the whole text by hand: it is no longer that file.
    private void OnReplaced()
    {
        _sourceName = null;
        _provenance = null;
    }

    private void OnCursorChanged((int Line, int Column) position) => _cursor = position;

    private async Task OnTextChangedAsync(string text)
    {
        if (_fold is not null)
        {
            return; // the editor is read-only and shows only the head; _text is the real input
        }

        var wasEmpty = IsEmpty;
        _text = text;
        _restoredNote = null;
        if (wasEmpty && text.Length > 0)
        {
            PickMode(text);
        }

        ScheduleSave();
        await RunAsync();
    }

    /// <summary>The first input in the empty state decides the direction: Base64 is decoded, anything else encoded.</summary>
    private void PickMode(string text)
    {
        if (!_modeChosen)
        {
            _mode = Base64Codec.LooksLikeBase64(text) ? Base64Mode.Decode : Base64Mode.Encode;
        }

        _kindAuto = true;
        if (_mode == Base64Mode.Encode)
        {
            _kind = Base64Kind.Text;
        }
    }

    /// <summary>
    /// Converts the current input off the render thread. A newer run cancels an older one (CancellationToken is .NET's
    /// context.Context); only the newest run's result is shown.
    /// </summary>
    private async Task RunAsync()
    {
        _run?.Cancel();
        _run?.Dispose();
        var cts = _run = new CancellationTokenSource();
        var request = new ConvertRequest(_mode, _kind, _text, _file?.Bytes, _file?.MimeType, _base64Url, _encoding, _wrap76, _ignoreInvalid);

        _tooLarge = _text.Length > MaxTextChars ? $"Input is too large to convert — the limit is {Base64Limits.MaxFileBytes / 1048576} MB" : null;
        if (_tooLarge is not null)
        {
            Show(ConvertResult.Empty, request);
            return;
        }

        ConvertResult result;
        try
        {
            // DEV NOTE: Task.Run moves the CPU work to the thread pool (like `go convert(...)` plus a channel for the
            // result); awaiting it frees the circuit to keep rendering and receiving keystrokes meanwhile.
            result = await Task.Run(() => Base64Converter.Run(request, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(cts, _run))
        {
            return; // a newer run started meanwhile
        }

        Show(result, request);
    }

    private void Show(ConvertResult result, ConvertRequest request)
    {
        _result = result;
        _resultFor = request;
        (_outputText, _outputCut) = ("", false);
        (_hex, _decodedText, _decodedTextCut) = (null, null, false);
        _markers = [];
        _highlights = [];

        switch (result)
        {
            case ConvertResult.Encoded encoded:
                (_outputText, _outputCut) = Cut(encoded.Output);
                break;

            case ConvertResult.Decoded decoded:
                if (_kindAuto)
                {
                    _kind = decoded.Sniff.IsImage ? Base64Kind.Image : decoded.Sniff.IsText ? Base64Kind.Text : Base64Kind.File;
                }

                if (_fold is null)
                {
                    _highlights = PrefixHighlight(request.Text, decoded.Decode.DataUriPrefixLength);
                }

                break;

            case ConvertResult.Failed { Error: DecodeResult.InvalidChar error } when _fold is null:
                var width = char.IsHighSurrogate(error.Character) ? 2 : 1;
                _markers =
                [
                    new EditorMarker(error.Line, error.Column, Base64Text.ErrorBody(request.Text, error), MarkerSeverity.Error,
                        EndColumn: error.Column + width, Inline: Base64Text.ErrorInline(request.Text, error)),
                ];
                break;
        }

        StateHasChanged();
    }

    // The data: prefix is dimmed and struck through in the editor. One highlight covers one line, and a prefix is
    // always on a single line (it has no line break), after any leading blank lines.
    private static IReadOnlyList<EditorHighlight> PrefixHighlight(string text, int prefixLength)
    {
        if (prefixLength == 0)
        {
            return [];
        }

        var start = 0;
        while (start < prefixLength && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        var before = text.AsSpan(0, start);
        var line = before.Count('\n') + 1;
        var column = start - (before.LastIndexOf('\n') + 1) + 1;
        return [new EditorHighlight(line, column, column + (prefixLength - start), "b64-dim")];
    }

    // An editor is given at most 512 KB; Copy, Download and "Use output as input" always use everything.
    private static (string Text, bool Cut) Cut(string text) =>
        text.Length <= Base64Limits.FoldChars ? (text, false) : (text[..Base64Limits.FoldChars], true);

    private string HexText => _hex ??= Decoded is { } d ? HexDump.Format(d.Decode.Bytes) : "";

    private string DecodedText
    {
        get
        {
            if (_decodedText is null && Decoded is { } d)
            {
                // Bytes that are not valid UTF-8 come out as U+FFFD (�), like Go's string(bytes) printed with %s.
                (_decodedText, _decodedTextCut) = Cut(Encoding.UTF8.GetString(d.Decode.Bytes));
            }

            return _decodedText ?? "";
        }
    }

    /// <summary>The decoded bytes are text that can be shown as such (Decode · Text falls back to hex otherwise).</summary>
    private static bool IsReadableText(ConvertResult.Decoded decoded) => decoded.Sniff.IsText || decoded.Sniff.MimeType == "image/svg+xml";

    /// <summary>The bytes the preview needs in the browser right now, or null.</summary>
    private byte[]? PreviewBytes =>
        Decoded is { } d && _kind != Base64Kind.Text && _view == OutputView.Preview && (d.Sniff.IsImage || (d.Sniff.IsPdf && _pdfViewer == true))
            ? d.Decode.Bytes
            : null;

    /// <summary>
    /// The preview pane shows the content itself (or "Preparing preview…" while that is unknown). A PDF is never put in
    /// a frame the browser cannot show it in: there the frame starts a download of its own, named after the blob's GUID.
    /// </summary>
    private bool CanPreview(ConvertResult.Decoded decoded) => decoded.Sniff.IsImage || (decoded.Sniff.IsPdf && _pdfViewer != false);

    /// <summary>The preview URL, once the browser holds exactly these bytes.</summary>
    private string? PreviewUrl(ConvertResult.Decoded decoded) => ReferenceEquals(_blobBytes, decoded.Decode.Bytes) ? _blobUrl : null;

    private async Task SendBlobAsync(ConvertResult.Decoded decoded)
    {
        var bytes = decoded.Decode.Bytes;
        if (ReferenceEquals(bytes, _blobBytes))
        {
            return;
        }

        (_blobBytes, _blobUrl) = (bytes, null);
        var url = await Js.SetOutputAsync(bytes, decoded.Sniff.MimeType);
        if (ReferenceEquals(bytes, _blobBytes))
        {
            _blobUrl = url;
        }
    }

    // Before Copy, Download or "Use output as input": the result must belong to the input as it is now.
    private async Task EnsureCurrentAsync()
    {
        if (_fold is null && _editor is not null && !ShowsFile)
        {
            await _editor.FlushAsync(); // reports an edit still inside the debounce, which converts it
        }

        if (_resultFor is null || !ReferenceEquals(_resultFor.Text, _text))
        {
            await RunAsync();
        }
    }

    // ---- options --------------------------------------------------------------------------------------------

    internal async Task SetModeAsync(Base64Mode mode)
    {
        _modeChosen = true;
        if (_mode == mode)
        {
            return;
        }

        _mode = mode;
        _kindAuto = true;
        if (mode == Base64Mode.Encode)
        {
            _fold = null;
            // Back to encoding: text in the editor wins; with none, the file that is still loaded is the input.
            _kind = _file is null || _text.Length > 0 ? Base64Kind.Text
                : _file.MimeType.StartsWith("image/", StringComparison.Ordinal) ? Base64Kind.Image : Base64Kind.File;
        }

        await OptionsChangedAsync();
    }

    internal Task ToggleModeAsync() => SetModeAsync(_mode == Base64Mode.Encode ? Base64Mode.Decode : Base64Mode.Encode);

    internal async Task SetKindAsync(Base64Kind kind)
    {
        _kind = kind;
        _kindAuto = false; // the user's pick stands until the input is replaced
        await OptionsChangedAsync();
    }

    internal Task ToggleUrlAsync()
    {
        _base64Url = !_base64Url;
        Toasts.Show(_base64Url ? "base64url on — encodes with - and _, no padding" : "base64url off — encodes with + and /, padded", icon: "link");
        return OptionsChangedAsync();
    }

    internal Task ToggleWrapAsync()
    {
        _wrap76 = !_wrap76;
        return OptionsChangedAsync();
    }

    internal Task SetEncodingAsync(TextEncodingKind encoding)
    {
        _encoding = encoding;
        return OptionsChangedAsync();
    }

    internal void SetView(OutputView view)
    {
        _view = view;
        ScheduleSave();
    }

    private void OnFileNameInput(ChangeEventArgs e)
    {
        _fileName = CleanFileName(e.Value?.ToString());
        ScheduleSave();
    }

    // Characters that Windows or macOS refuse in a file name; a name cannot be a path.
    private static string CleanFileName(string? name)
    {
        var clean = string.Concat((name ?? "").Where(c => c >= ' ' && !"\\/:*?\"<>|".Contains(c))).Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }

    private async Task OptionsChangedAsync()
    {
        ScheduleSave();
        if (!IsEmpty)
        {
            await RunAsync();
        }
    }

    internal async Task ConvertNowAsync()
    {
        if (_fold is null && _editor is not null && !ShowsFile)
        {
            await _editor.FlushAsync();
        }

        await RunAsync();
    }

    internal async Task IgnoreInvalidAsync()
    {
        _ignoreInvalid = true;
        await RunAsync();
    }

    internal async Task JumpToErrorAsync()
    {
        if (_result is not ConvertResult.Failed { Error: DecodeResult.InvalidChar error })
        {
            return;
        }

        if (_fold is not null)
        {
            _fold = null; // the error may be in the folded part
            StateHasChanged();
            await Task.Yield(); // let the editor receive the full text first
        }

        if (_editor is not null)
        {
            await _editor.RevealLineAsync(error.Line, error.Column);
            await _editor.FocusAsync();
        }
    }

    internal void ShowAll() => _fold = null;

    // ---- actions --------------------------------------------------------------------------------------------

    private IReadOnlyList<PageAction> BuildActions()
    {
        Func<Task> Handler(string id) => id switch
        {
            Base64Tool.Run => ConvertNowAsync,
            Base64Tool.SwitchMode => ToggleModeAsync,
            Base64Tool.UseOutput => UseOutputAsInputAsync,
            Base64Tool.ToggleUrl => ToggleUrlAsync,
            Base64Tool.OpenFile => Js.OpenFileAsync,
            Base64Tool.Paste => PasteAsync,
            Base64Tool.CopyOutput => CopyOutputAsync,
            Base64Tool.Download => DownloadAsync,
            Base64Tool.CopyDataUri => CopyDataUriAsync,
            Base64Tool.Clear => ClearAsync,
            _ => () => Task.CompletedTask,
        };

        return _tool.Actions.Select(a => new PageAction(a, EventCallback.Factory.Create(this, Handler(a.Id)))).ToList();
    }

    internal async Task CopyOutputAsync()
    {
        await EnsureCurrentAsync();
        switch (_result)
        {
            case ConvertResult.Encoded encoded:
                await CopyTextAsync(encoded.Output, $"Copied output ({ByteSize.Format(encoded.Output.Length)})");
                break;

            case ConvertResult.Decoded decoded when decoded.Sniff.IsImage && _kind != Base64Kind.Text && _view == OutputView.Preview:
                await SendBlobAsync(decoded);
                Toasts.Show(await Js.CopyImageAsync() ? "Copied image" : "The browser blocked copying the image — use Download instead",
                    icon: "copy");
                break;

            case ConvertResult.Decoded decoded when IsReadableText(decoded) && !(_kind != Base64Kind.Text && _view == OutputView.Hex):
                var text = Encoding.UTF8.GetString(decoded.Decode.Bytes);
                await CopyTextAsync(text, $"Copied decoded text ({ByteSize.Format(decoded.Decode.Bytes.Length)})");
                break;

            case ConvertResult.Decoded decoded:
                var cut = decoded.Decode.Bytes.Length > HexDump.MaxBytes ? " (first 64 KB)" : "";
                await CopyTextAsync(HexText, $"Copied hex dump{cut} — the bytes are not text; use Download for the file");
                break;

            default:
                Toasts.Show("No output to copy", icon: "info");
                break;
        }
    }

    internal async Task CopyDataUriAsync()
    {
        await EnsureCurrentAsync();
        var uri = _result switch
        {
            ConvertResult.Encoded encoded => Base64Codec.ToDataUri(encoded.Source, encoded.MimeType),
            ConvertResult.Decoded decoded => Base64Codec.ToDataUri(decoded.Decode.Bytes, decoded.Sniff.IsText ? Base64Converter.TextMimeUtf8 : decoded.Sniff.MimeType),
            _ => null,
        };
        if (uri is null)
        {
            Toasts.Show("No output to copy", icon: "info");
            return;
        }

        await CopyTextAsync(uri, $"Copied data: URI ({ByteSize.Format(uri.Length)})");
    }

    private async Task CopyTextAsync(string text, string done) =>
        Toasts.Show(await Js.CopyTextAsync(text) ? done : "The browser blocked clipboard access", icon: "copy");

    /// <summary>The download name: the file name field plus the extension detected from the content.</summary>
    private string DownloadName(ConvertResult.Decoded decoded) =>
        (_fileName.Length == 0 ? Base64Options.DefaultFileName : _fileName) + decoded.Sniff.Extension;

    internal async Task DownloadAsync()
    {
        await EnsureCurrentAsync();
        if (_result is not ConvertResult.Decoded decoded)
        {
            Toasts.Show(_mode == Base64Mode.Encode ? "Download saves a decoded file — switch to Decode first" : "No decoded file to download", icon: "info");
            return;
        }

        await SendBlobAsync(decoded);
        var name = DownloadName(decoded);
        // The desktop window asks where to save (when its webview can); a browser tab downloads as usual.
        var outcome = await Js.DownloadAsync(name, preferDialog: App.Channel == AppChannel.Desktop);
        if (outcome is Base64SaveOutcome.Saved or Base64SaveOutcome.Downloaded)
        {
            Toasts.Show($"Saved {name} ({ByteSize.Format(decoded.Decode.Bytes.Length)})", icon: "download");
        }
    }

    /// <summary>Moves the output into the input and flips the direction, to check a round trip or keep working.</summary>
    internal async Task UseOutputAsInputAsync()
    {
        await EnsureCurrentAsync();
        switch (_result)
        {
            case ConvertResult.Encoded encoded:
                var name = _resultFor?.Kind == Base64Kind.Text ? null : _file?.Name;
                _mode = Base64Mode.Decode;
                await SetInputAsync(encoded.Output, name is null ? null : name + ".b64", "from output", fileStem: name is null ? null : Base64Text.Stem(name));
                break;

            case ConvertResult.Decoded decoded when IsReadableText(decoded):
                _mode = Base64Mode.Encode;
                _kind = Base64Kind.Text;
                await SetInputAsync(Encoding.UTF8.GetString(decoded.Decode.Bytes), null, "from output");
                break;

            case ConvertResult.Decoded decoded:
                // Bytes that are not text cannot go into the editor: they become the file being encoded.
                _mode = Base64Mode.Encode;
                _kind = decoded.Sniff.IsImage ? Base64Kind.Image : Base64Kind.File;
                await SetFileAsync(new LoadedFile(DownloadName(decoded), decoded.Decode.Bytes, decoded.Sniff.MimeType, null), "from output");
                break;

            default:
                Toasts.Show("No output to use as input", icon: "info");
                break;
        }
    }

    internal async Task PasteAsync()
    {
        if (!await Js.ReadClipboardAsync())
        {
            Toasts.Show($"Clipboard access was blocked — press {new KeyChord("Mod+V").ToDisplayString(Platform)} in the input instead",
                icon: "info", duration: TimeSpan.FromSeconds(7));
            if (_editor is not null)
            {
                await _editor.FocusAsync();
            }

            return;
        }

        var text = await Js.TakeTextAsync();
        if (text.Length == 0)
        {
            Toasts.Show("The clipboard has no text", icon: "info");
            return;
        }

        if (IsEmpty)
        {
            PickMode(text);
        }
        else if (_mode == Base64Mode.Encode)
        {
            _kind = Base64Kind.Text; // pasted text is encoded as text, not as the file that was open
        }

        await SetInputAsync(text, null, "from clipboard");
    }

    internal Task LoadSampleAsync()
    {
        _mode = Base64Mode.Decode;
        return SetInputAsync(Base64Samples.InvoiceBase64, Base64Samples.InvoiceFileName, "sample", fileStem: Base64Text.Stem(Base64Samples.InvoiceFileName));
    }

    internal async Task ClearAsync()
    {
        if (_fold is null && _editor is not null && !ShowsFile)
        {
            await _editor.FlushAsync();
        }

        if (IsEmpty)
        {
            Toasts.Show("Nothing to clear", icon: "info");
            return;
        }

        var before = (_text, _file, _sourceName, _provenance, _mode, _kind, _kindAuto, _ignoreInvalid, _fileName, _fold);
        (_text, _file, _sourceName, _provenance, _ignoreInvalid, _fold, _kindAuto) = ("", null, null, null, false, null, true);
        _restoredNote = null;
        _kind = Base64Kind.Text; // the empty page starts from text again
        _modeChosen = false;
        ScheduleSave();
        await RunAsync();
        Toasts.Show("Input cleared", icon: "trash", undo: async () =>
        {
            (_text, _file, _sourceName, _provenance, _mode, _kind, _kindAuto, _ignoreInvalid, _fileName, _fold) = before;
            ScheduleSave();
            await RunAsync();
        });
    }

    // A new text input from outside the editor (file, clipboard, sample, output).
    private async Task SetInputAsync(string text, string? sourceName, string? provenance, string? fileStem = null)
    {
        (_text, _file, _sourceName, _provenance) = (text, null, sourceName, provenance);
        (_ignoreInvalid, _kindAuto, _restoredNote) = (false, true, null);
        _fileName = CleanFileName(fileStem ?? Base64Options.DefaultFileName);
        _fold = _mode == Base64Mode.Decode ? Base64Text.Fold(text) : null;
        ScheduleSave();
        await RunAsync();
    }

    // A new file to encode.
    private async Task SetFileAsync(LoadedFile file, string provenance)
    {
        (_text, _file, _sourceName, _provenance) = ("", file, file.Name, provenance);
        (_ignoreInvalid, _kindAuto, _restoredNote, _fold) = (false, true, null, null);
        ScheduleSave();
        await RunAsync();
    }

    // ---- files ----------------------------------------------------------------------------------------------

    private Task OnFileLoadedAsync(string name, long size, string mimeType, string? url, string how) => InvokeAsync(async () =>
    {
        var bytes = await Js.TakeBytesAsync();
        var provenance = how == "dropped" ? "dropped file" : "opened file";

        // A .b64 / .base64 file, or a text file that is nothing but Base64, is something to decode.
        string? base64 = null;
        if (Base64Text.IsBase64FileName(name) || ContentSniffer.IsText(bytes))
        {
            var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
            if (Base64Text.IsBase64FileName(name) || Base64Codec.LooksLikeBase64(text))
            {
                base64 = text;
            }
        }

        if (base64 is not null)
        {
            _mode = Base64Mode.Decode;
            await SetInputAsync(base64, name, provenance, fileStem: Base64Text.Stem(name));
            Toasts.Show($"Opened {name} ({ByteSize.Format(size)}) — decoding its Base64", icon: "file");
            return;
        }

        var image = mimeType.StartsWith("image/", StringComparison.Ordinal) || ContentSniffer.Sniff(bytes).IsImage;
        _mode = Base64Mode.Encode;
        _kind = image ? Base64Kind.Image : Base64Kind.File;
        await SetFileAsync(new LoadedFile(name, bytes, mimeType, url), provenance);
        Toasts.Show($"Opened {name} ({ByteSize.Format(size)}) — encoding it", icon: "file");
    });

    private Task OnFileRejectedAsync(string name, long size) => InvokeAsync(() =>
    {
        Toasts.Show(Base64Text.TooLarge(name, size), icon: "alert-circle", duration: TimeSpan.FromSeconds(7));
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

            StateHasChanged(); // lets bUnit's WaitForAssertion see the save; nothing visible changes
        });
    }

    private async Task SaveAsync()
    {
        await State.SetAsync(ToolId, "options", Base64Options.From(_mode, _kind, _base64Url, _encoding, _wrap76, _view, _fileName));

        // Only text up to 1 MB is kept. A file being encoded, or a longer text, leaves its size behind so the next
        // session can say why the input is gone.
        Base64Input input;
        if (ShowsFile && _file is not null)
        {
            input = new Base64Input("", _file.Name, _file.Bytes.LongLength);
        }
        else
        {
            var bytes = Encoding.UTF8.GetByteCount(_text);
            input = bytes <= Base64Limits.MaxPersistedInputBytes ? new Base64Input(_text, _sourceName) : new Base64Input("", _sourceName, bytes);
        }

        await State.SetAsync(ToolId, "input", input);
    }
}
