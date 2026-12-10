using System.Text;
using DevTools.Core.JsonViewer;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonViewer;

/// <summary>Called by <c>jsonViewer.js</c>: a file was opened or dropped, text was pasted into the tree, or a file could not be used.</summary>
public sealed class ViewerCallbacks(Func<string, long, Task> onFileLoaded, Func<string, Task> onFileRejected, Func<Task> onTreePaste)
{
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    [JSInvokable]
    public Task OnFileLoaded(string name, long size) => onFileLoaded(name, size);

    /// <param name="message">"Not a text file: photo.png" or "File too large (52.3 MB). The limit is 50 MB."</param>
    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);

    /// <summary>Mod+V while the tree had focus: the pasted text waits in JS (a paste event needs no permission).</summary>
    [JSInvokable]
    public Task OnTreePaste() => onTreePaste();
}

/// <summary>The only C# that talks to <c>wwwroot/js/jsonViewer.js</c>: files, drag-and-drop, clipboard, tree focus and scrolling, split resizing.</summary>
// DEV NOTE: as in the Validator, text coming from the browser can be megabytes while one SignalR message from the
// browser is capped at 32 KB, so JS holds it and .NET pulls it as a stream (IJSStreamReference).
public sealed class ViewerInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/jsonViewer.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop, the tree's paste and arrow-key handling, and the split divider.</summary>
    public async Task InitAsync(DotNetObjectReference<ViewerCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = ViewerText.MaxInputBytes });

    /// <summary>Opens the browser's file picker; the result arrives through <see cref="ViewerCallbacks"/>.</summary>
    public async Task OpenFileAsync() => await (await Module).InvokeVoidAsync("openFile");

    /// <summary>Reads the clipboard into JS. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() => await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The text JS is holding (from a file, a paste or the clipboard), streamed.</summary>
    public async Task<string> TakeTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText");
        await using var stream = await reference.OpenReadStreamAsync(ViewerText.MaxInputBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    /// <summary>Scrolls the tree so row <paramref name="row"/> (0-based, among the visible rows) is in view, and optionally focuses the tree.</summary>
    public async Task RevealRowAsync(int row, bool focus) => await (await Module).InvokeVoidAsync("revealRow", row, focus);

    /// <summary>Focuses and selects the search box.</summary>
    public async Task FocusSearchAsync() => await (await Module).InvokeVoidAsync("focusSearch");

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
