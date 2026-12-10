using System.Text;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonNormalizer;

/// <summary>Called by <c>jsonNormalizer.js</c>: a file was opened or dropped, or could not be used.</summary>
public sealed class NormalizerCallbacks(Func<string, long, bool, Task> onFileLoaded, Func<string, Task> onFileRejected)
{
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    /// <param name="bom">The file started with a UTF-8 byte order mark (removed from the text).</param>
    [JSInvokable]
    public Task OnFileLoaded(string name, long size, bool bom) => onFileLoaded(name, size, bom);

    /// <param name="message">"Not a text file: photo.png" or "File too large (52.3 MB). The limit is 50 MB."</param>
    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);
}

/// <summary>How <see cref="NormalizerInterop.DownloadAsync"/> ended.</summary>
public enum NormalizerSaveOutcome
{
    /// <summary>Written through a save dialog (desktop window).</summary>
    Saved,

    /// <summary>Handed to the browser as a download.</summary>
    Downloaded,

    /// <summary>The user closed the save dialog.</summary>
    Cancelled,
}

/// <summary>The only C# that talks to <c>wwwroot/js/jsonNormalizer.js</c>: files, drag-and-drop, clipboard, save, split.</summary>
// DEV NOTE: same shape as the Minifier's interop (each tool keeps its own, so a tool can be removed alone). Text from the browser can be megabytes but a browser → server
// SignalR message is capped at 32 KB, so JS keeps it and .NET pulls it as a stream (IJSStreamReference). The other
// direction (server → browser: copy, download, the output editor's text) has no such cap.
public sealed class NormalizerInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/jsonNormalizer.js";

    /// <summary>Largest input accepted (files are also checked in JS before reading).</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop on the page and the split divider.</summary>
    public async Task InitAsync(DotNetObjectReference<NormalizerCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = MaxFileBytes });

    /// <summary>Opens the browser's file picker; the result arrives through <see cref="NormalizerCallbacks"/>.</summary>
    public async Task OpenFileAsync() => await (await Module).InvokeVoidAsync("openFile");

    /// <summary>Reads the clipboard into JS. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() => await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The text JS is holding (from a file or the clipboard), streamed.</summary>
    public async Task<string> TakeTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText");
        await using var stream = await reference.OpenReadStreamAsync(MaxFileBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    /// <summary>
    /// Saves the output. <paramref name="preferDialog"/> (the desktop window) asks where with a save dialog when the
    /// webview supports one; otherwise the file is downloaded as in any browser.
    /// </summary>
    public async Task<NormalizerSaveOutcome> DownloadAsync(string fileName, string text, bool preferDialog)
    {
        var outcome = await (await Module).InvokeAsync<string>("download", fileName, text, preferDialog);
        return outcome switch
        {
            "saved" => NormalizerSaveOutcome.Saved,
            "cancelled" => NormalizerSaveOutcome.Cancelled,
            _ => NormalizerSaveOutcome.Downloaded,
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

    /// <summary>Removes the page's document listeners (the page is going away, the tab stays).</summary>
    public async Task DetachAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("dispose");
        }
    }
}
