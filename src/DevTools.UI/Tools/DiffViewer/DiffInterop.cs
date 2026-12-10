using System.Text;
using DevTools.Core.Diff;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.DiffViewer;

/// <summary>Called by <c>diffViewer.js</c>: a file was opened or dropped on a side, or a file could not be used.</summary>
public sealed class DiffCallbacks(Func<DiffSide, string, long, Task> onFileLoaded, Func<string, Task> onFileRejected)
{
    /// <param name="side">"left" or "right".</param>
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    [JSInvokable]
    public Task OnFileLoaded(string side, string name, long size) =>
        onFileLoaded(side == "left" ? DiffSide.Left : DiffSide.Right, name, size);

    /// <param name="message">"Not a text file: photo.png" or "File too large (52.3 MB). The limit is 25 MB."</param>
    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);
}

/// <summary>The only C# that talks to <c>wwwroot/js/diffViewer.js</c>: files per side, drag-and-drop, clipboard.</summary>
// DEV NOTE: as in the JSON tools, a file's text can be megabytes while one SignalR message from the browser is capped
// at 32 KB, so JS keeps it and .NET pulls it as a stream (IJSStreamReference) — one held text per side.
public sealed class DiffInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/diffViewer.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop on the page (a drop goes to the side under the pointer; two files fill both).</summary>
    public async Task InitAsync(DotNetObjectReference<DiffCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = DiffLimits.MaxFileBytes });

    /// <summary>Opens the browser's file picker for one side; the result arrives through <see cref="DiffCallbacks"/>.</summary>
    public async Task OpenFileAsync(DiffSide side) => await (await Module).InvokeVoidAsync("openFile", SideName(side));

    /// <summary>Reads the clipboard into the side's held text. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync(DiffSide side) => await (await Module).InvokeAsync<bool>("readClipboard", SideName(side));

    /// <summary>The text JS is holding for a side (from a file or the clipboard), streamed.</summary>
    public async Task<string> TakeTextAsync(DiffSide side)
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText", SideName(side));
        await using var stream = await reference.OpenReadStreamAsync(DiffLimits.MaxFileBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    private static string SideName(DiffSide side) => side == DiffSide.Left ? "left" : "right";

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

    /// <summary>Removes the page's document listeners (the page is going away, the tab stays).</summary>
    public async Task DetachAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("dispose");
        }
    }
}
