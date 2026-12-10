using System.Text;
using DevTools.Core.Uuid;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Uuid;

/// <summary>Called by <c>uuid.js</c> when a .txt / .csv was dropped, or refused.</summary>
public sealed class UuidCallbacks(Func<string, long, Task> onFileDropped, Func<string, long, string, Task> onFileRejected)
{
    /// <summary>A .txt or .csv within the size limit; its bytes wait in JS for <see cref="UuidInterop.TakeFileTextAsync"/>.</summary>
    [JSInvokable]
    public Task OnFileDropped(string name, long size) => onFileDropped(name, size);

    /// <param name="name">File name.</param>
    /// <param name="size">Size in bytes.</param>
    /// <param name="reason"><c>"size"</c> (over 5 MB) or <c>"type"</c> (not .txt / .csv).</param>
    [JSInvokable]
    public Task OnFileRejected(string name, long size, string reason) => onFileRejected(name, size, reason);
}

/// <summary>How <see cref="UuidInterop.DownloadAsync"/> ended.</summary>
public enum UuidSaveOutcome
{
    /// <summary>Written through a save dialog (desktop window).</summary>
    Saved,

    /// <summary>Handed to the browser as a download.</summary>
    Downloaded,

    /// <summary>The user closed the save dialog.</summary>
    Cancelled,
}

/// <summary>The only C# that talks to <c>wwwroot/js/uuid.js</c>: drag-and-drop, clipboard, download.</summary>
public sealed class UuidInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/uuid.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    /// <summary>Starts drag-and-drop on the page.</summary>
    public async Task InitAsync(DotNetObjectReference<UuidCallbacks> callbacks) =>
        await (await Module).InvokeVoidAsync("init", callbacks, new { maxBytes = UuidLimits.MaxDropBytes });

    /// <summary>
    /// The dropped file's text. It is pulled as a stream: one SignalR message from the browser is capped at 32 KB,
    /// and the file may be 5 MB.
    /// </summary>
    public async Task<string> TakeFileTextAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeBytes");
        await using var stream = await reference.OpenReadStreamAsync(UuidLimits.MaxDropBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync();
    }

    /// <summary>The clipboard's text (its first 4 KB), or null when the browser refused (permission, insecure context).</summary>
    public async Task<string?> ReadClipboardAsync() => await (await Module).InvokeAsync<string?>("readClipboard");

    public async Task<bool> CopyTextAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    /// <summary>
    /// Saves <paramref name="text"/> as <paramref name="fileName"/>. <paramref name="preferDialog"/> (the desktop
    /// window) asks where with a save dialog when the webview supports one; otherwise the file is downloaded.
    /// </summary>
    public async Task<UuidSaveOutcome> DownloadAsync(string fileName, string text, bool preferDialog)
    {
        var outcome = await (await Module).InvokeAsync<string>("download", fileName, text, preferDialog);
        return outcome switch
        {
            "saved" => UuidSaveOutcome.Saved,
            "cancelled" => UuidSaveOutcome.Cancelled,
            _ => UuidSaveOutcome.Downloaded,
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
