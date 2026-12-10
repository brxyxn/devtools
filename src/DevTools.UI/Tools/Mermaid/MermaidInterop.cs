using System.Text;
using DevTools.Core.Mermaid;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Mermaid;

/// <summary>Called by <c>mermaid-interop.js</c>: a file arrived, zoom changed, the divider was dragged.</summary>
// DEV NOTE: JS can only call .NET methods marked [JSInvokable] on an object it holds as a DotNetObjectReference;
// wrapping delegates keeps the attribute off the page component (see EditorCallbacks).
public sealed class MermaidCallbacks(
    Func<string, long, Task> onFileLoaded,
    Func<string, Task> onFileRejected,
    Func<double, Task> onZoom,
    Func<double, Task> onSplit)
{
    [JSInvokable]
    public Task OnFileLoaded(string name, long size) => onFileLoaded(name, size);

    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);

    /// <summary>The preview's zoom (1 = 100 %), at most every 100 ms while it changes.</summary>
    [JSInvokable]
    public Task OnZoom(double zoom) => onZoom(zoom);

    /// <summary>The divider was dragged to this source width, in percent.</summary>
    [JSInvokable]
    public Task OnSplit(double percent) => onSplit(percent);
}

/// <summary>What a render reported: success with its time and size, or mermaid's error.</summary>
// DEV NOTE: Blazor deserialises the JS object into this record by property name (System.Text.Json, camelCase), the
// way `JSON.parse` would fill a TS interface — but checked against the declared types.
public sealed record RenderResult(bool Ok, double Ms, double Width, double Height, RenderError? Error);

public sealed record RenderError(string Message, int? Line, int? Column);

/// <summary>What an export did: "saved" (dialog), "downloaded", "cancelled" or "failed".</summary>
public sealed record ExportOutcome(string Outcome, int Width, int Height, double? Reduced, string? Message);

public sealed record DiagramSize(double Width, double Height);

/// <summary>The only C# that talks to <c>Scripts/mermaid-interop.js</c> (mermaid.js, pan/zoom, export, files).</summary>
public sealed class MermaidInterop(IJSRuntime js) : IAsyncDisposable
{
    // Built by Vite into wwwroot/dist/ with mermaid and jsPDF (see vite.config.js).
    private const string ModulePath = "./_content/devtools-ui/dist/mermaid-interop.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop and the "+" key on the page. Returns whether the window is narrow (≤ 860 px).</summary>
    public async Task<bool> InitAsync(DotNetObjectReference<MermaidCallbacks> callbacks) =>
        await (await Module).InvokeAsync<bool>("init", callbacks, new { maxBytes = MermaidLimits.MaxFileBytes });

    /// <summary>Renders into the preview; on a parse error the previous diagram stays.</summary>
    public async Task<RenderResult> RenderAsync(string source, DiagramTheme theme) =>
        await (await Module).InvokeAsync<RenderResult>("render", source, MermaidText.ThemeId(theme));

    /// <summary>Forgets the last diagram (another one is opened, or the source was emptied).</summary>
    public async Task ClearAsync() => await (await Module).InvokeVoidAsync("clear");

    public async Task<DiagramSize> SizeAsync() => await (await Module).InvokeAsync<DiagramSize>("size");

    /// <summary>Wires pan/zoom on a newly drawn canvas and puts the last diagram on it.</summary>
    public async Task AttachCanvasAsync() => await (await Module).InvokeVoidAsync("attachCanvas");

    public async Task AttachDividerAsync() =>
        await (await Module).InvokeVoidAsync("attachDivider", MermaidLimits.MinSplit, MermaidLimits.MaxSplit);

    public async Task ZoomByAsync(double factor) => await (await Module).InvokeVoidAsync("zoomBy", factor);

    public async Task ZoomResetAsync() => await (await Module).InvokeVoidAsync("zoomReset");

    public async Task FitAsync() => await (await Module).InvokeVoidAsync("fit");

    public async Task<ExportOutcome> ExportAsync(ExportOptions options, bool preferPicker) =>
        await (await Module).InvokeAsync<ExportOutcome>("exportFile", Wire(options, preferPicker));

    public async Task ShowExportPreviewAsync(ExportOptions options) =>
        await (await Module).InvokeVoidAsync("showExportPreview", Wire(options, false));

    public async Task<bool> CopyPngAsync(ExportOptions options) => await (await Module).InvokeAsync<bool>("copyPng", Wire(options, false));

    /// <summary>The SVG's size in bytes, or -1 when the clipboard refused.</summary>
    public async Task<long> CopySvgAsync(ExportOptions options) => await (await Module).InvokeAsync<long>("copySvg", Wire(options, false));

    public async Task<bool> CopyTextAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    /// <summary>Opens the browser's file picker; the file arrives through <see cref="MermaidCallbacks.OnFileLoaded"/>.</summary>
    public async Task OpenFileAsync() => await (await Module).InvokeVoidAsync("openFile");

    /// <summary>Reads the clipboard into the held text. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() => await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The text JS is holding (from a file or the clipboard), streamed past SignalR's 32 KB message cap.</summary>
    public async Task<string> TakeTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText");
        await using var stream = await reference.OpenReadStreamAsync(MermaidLimits.MaxFileBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    /// <summary>Focuses an element (and selects an input's text).</summary>
    public async Task FocusAsync(string selector) => await (await Module).InvokeVoidAsync("focus", selector);

    public async Task<bool> IsNarrowAsync() => await (await Module).InvokeAsync<bool>("isNarrow");

    private static object Wire(ExportOptions o, bool preferPicker) => new
    {
        format = o.Format.ToString().ToLowerInvariant(),
        scale = o.Scale,
        transparent = o.Transparent,
        theme = o.Theme switch
        {
            ExportTheme.ForceLight => "light",
            ExportTheme.ForceDark => "dark",
            _ => "as",
        },
        fileName = o.FileName,
        preferPicker,
    };

    /// <summary>Removes the page's document listeners (the page is going away, the tab stays).</summary>
    public async Task DetachAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("dispose");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is null)
        {
            return;
        }

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("dispose");
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The tab is gone; nothing to clean up in the browser.
        }
    }
}
