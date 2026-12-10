using System.Text;
using DevTools.Core.RegexChecker;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.RegexChecker;

/// <summary>Called by <c>regex.js</c>: a test-text file was opened or dropped, or could not be used.</summary>
public sealed class RegexCallbacks(Func<string, long, Task> onFileLoaded, Func<string, Task> onFileRejected)
{
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    [JSInvokable]
    public Task OnFileLoaded(string name, long size) => onFileLoaded(name, size);

    /// <param name="message">"photo.png doesn't look like text" or "File too large (7.3 MB). The limit is 5 MB."</param>
    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);
}

/// <summary>The only C# that talks to <c>wwwroot/js/regex.js</c>: files, drag-and-drop, clipboard, focus.</summary>
// DEV NOTE: same shape as the JSON tools' interop. Browser → server text is pulled as a stream (IJSStreamReference)
// because a SignalR message from the browser is capped at 32 KB; server → browser (copy) has no such cap.
public sealed class RegexInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/regex.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop on the page.</summary>
    public async Task InitAsync(DotNetObjectReference<RegexCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = RegexLimits.MaxTextBytes });

    /// <summary>Opens the browser's file picker; the result arrives through <see cref="RegexCallbacks"/>.</summary>
    public async Task OpenFileAsync() => await (await Module).InvokeVoidAsync("openFile");

    /// <summary>Reads the clipboard into JS. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() => await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The text JS is holding (from a file or the clipboard), streamed.</summary>
    public async Task<string> TakeTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText");
        await using var stream = await reference.OpenReadStreamAsync(RegexLimits.MaxTextBytes * 4);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    public async Task FocusIdAsync(string id) => await (await Module).InvokeVoidAsync("focusId", id);

    public async Task ScrollRowIntoViewAsync(int index, int rowHeight) =>
        await (await Module).InvokeVoidAsync("scrollRowIntoView", index, rowHeight);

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
