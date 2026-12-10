using System.Text;
using DevTools.Core.Base64;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Base64;

/// <summary>Called by <c>base64.js</c>: a file was opened or dropped, or was over the size limit.</summary>
public sealed class Base64Callbacks(Func<string, long, string, string?, string, Task> onFileLoaded, Func<string, long, Task> onFileRejected)
{
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    /// <param name="mimeType">The browser's guess from the extension ("application/pdf"), or "".</param>
    /// <param name="url">An object URL for an image file's thumbnail; null for other files.</param>
    /// <param name="how">"opened" (file picker) or "dropped".</param>
    [JSInvokable]
    public Task OnFileLoaded(string name, long size, string mimeType, string? url, string how) => onFileLoaded(name, size, mimeType, url, how);

    /// <summary>The file is larger than <see cref="Base64Limits.MaxFileBytes"/>; nothing was read.</summary>
    [JSInvokable]
    public Task OnFileRejected(string name, long size) => onFileRejected(name, size);
}

/// <summary>How <see cref="Base64Interop.DownloadAsync"/> ended.</summary>
public enum Base64SaveOutcome
{
    /// <summary>Written through a save dialog (desktop window).</summary>
    Saved,

    /// <summary>Handed to the browser as a download.</summary>
    Downloaded,

    /// <summary>The user closed the save dialog.</summary>
    Cancelled,

    /// <summary>The browser had no decoded bytes to save.</summary>
    Nothing,
}

/// <summary>The only C# that talks to <c>wwwroot/js/base64.js</c>: files, drag-and-drop, clipboard, preview blob, save.</summary>
// DEV NOTE: bytes cross the Blazor circuit as streams in both directions here. Browser → .NET must be a stream
// (IJSStreamReference) because one SignalR message from the browser is capped at 32 KB. .NET → browser uses
// DotNetStreamReference so a 50 MB file is sent in chunks instead of one giant message. Think of both as an
// io.Reader handed across the wire (Go), or a ReadableStream (TypeScript).
public sealed class Base64Interop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/base64.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>
    /// Starts drag-and-drop on the page and the split divider. Returns whether the browser can show a PDF in a frame
    /// (<c>navigator.pdfViewerEnabled</c>).
    /// </summary>
    public async Task<bool> InitAsync(DotNetObjectReference<Base64Callbacks> callbacks) =>
        await (await Module).InvokeAsync<bool>("init", callbacks, new { maxBytes = Base64Limits.MaxFileBytes });

    /// <summary>Opens the browser's file picker (any type); the result arrives through <see cref="Base64Callbacks"/>.</summary>
    public async Task OpenFileAsync() => await (await Module).InvokeVoidAsync("openFile");

    /// <summary>Reads the clipboard into JS. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() => await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The bytes JS is holding (a file, or clipboard text as UTF-8), streamed.</summary>
    public async Task<byte[]> TakeBytesAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeBytes");
        await using var stream = await reference.OpenReadStreamAsync(Base64Limits.MaxFileBytes);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>The clipboard text JS is holding.</summary>
    public async Task<string> TakeTextAsync() => Encoding.UTF8.GetString(await TakeBytesAsync());

    public async Task<bool> CopyTextAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    /// <summary>Copies the decoded image (see <see cref="SetOutputAsync"/>) to the clipboard as PNG.</summary>
    public async Task<bool> CopyImageAsync() => await (await Module).InvokeAsync<bool>("copyImage");

    /// <summary>
    /// Sends the decoded bytes to the browser, which keeps them as a Blob for the preview, download and image copy.
    /// Returns the Blob's object URL, or null when a newer call overtook this one.
    /// </summary>
    public async Task<string?> SetOutputAsync(byte[] bytes, string mimeType)
    {
        using var reference = new DotNetStreamReference(new MemoryStream(bytes, writable: false));
        return await (await Module).InvokeAsync<string?>("setOutput", reference, mimeType);
    }

    /// <summary>
    /// Saves the bytes last sent with <see cref="SetOutputAsync"/>. <paramref name="preferDialog"/> (the desktop
    /// window) asks where with a save dialog when the webview supports one; otherwise the file is downloaded.
    /// </summary>
    public async Task<Base64SaveOutcome> DownloadAsync(string fileName, bool preferDialog)
    {
        var outcome = await (await Module).InvokeAsync<string>("download", fileName, preferDialog);
        return outcome switch
        {
            "saved" => Base64SaveOutcome.Saved,
            "cancelled" => Base64SaveOutcome.Cancelled,
            "none" => Base64SaveOutcome.Nothing,
            _ => Base64SaveOutcome.Downloaded,
        };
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

    /// <summary>Removes the page's document listeners and frees its blobs (the page is going away, the tab stays).</summary>
    public async Task DetachAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("dispose");
        }
    }
}
