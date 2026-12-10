using System.Text;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.JsonValidator;

/// <summary>Where a loaded file goes: the JSON input or the schema editor.</summary>
public enum FileTarget
{
    Input,
    Schema,
}

/// <summary>Called by <c>jsonValidator.js</c>: a file was opened or dropped, or could not be used.</summary>
public sealed class ValidatorCallbacks(Func<FileTarget, string, long, bool, Task> onFileLoaded, Func<string, Task> onFileRejected)
{
    /// <param name="target">Input or schema.</param>
    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    /// <param name="bom">The file started with a UTF-8 byte order mark (removed from the text).</param>
    [JSInvokable]
    public Task OnFileLoaded(FileTarget target, string name, long size, bool bom) => onFileLoaded(target, name, size, bom);

    /// <param name="message">"Not a text file: photo.png" or "File too large (52.3 MB). The limit is 50 MB."</param>
    [JSInvokable]
    public Task OnFileRejected(string message) => onFileRejected(message);
}

/// <summary>The only C# that talks to <c>wwwroot/js/jsonValidator.js</c>: files, drag-and-drop, clipboard, split resizing.</summary>
// DEV NOTE: text from a file or the clipboard can be megabytes, but SignalR caps a browser → server message at
// 32 KB. So JS keeps the text and .NET pulls it as a stream (IJSStreamReference), the way CodeEditor reads long
// editor contents.
public sealed class ValidatorInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/jsonValidator.js";

    /// <summary>Largest file accepted (also checked in JS before reading).</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop on the page and the split divider.</summary>
    public async Task InitAsync(DotNetObjectReference<ValidatorCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = MaxFileBytes });

    /// <summary>Opens the browser's file picker; the result arrives through <see cref="ValidatorCallbacks"/>.</summary>
    public async Task OpenFileAsync(FileTarget target) =>
        await (await Module).InvokeVoidAsync("openFile", target);

    /// <summary>Reads the clipboard into JS. False when the browser refused (permission, insecure context).</summary>
    public async Task<bool> ReadClipboardAsync() =>
        await (await Module).InvokeAsync<bool>("readClipboard");

    /// <summary>The text JS is holding (from a file or the clipboard), streamed.</summary>
    public async Task<string> TakeTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeText");
        await using var stream = await reference.OpenReadStreamAsync(MaxFileBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public async Task<bool> CopyAsync(string text) =>
        await (await Module).InvokeAsync<bool>("copyText", text);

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
