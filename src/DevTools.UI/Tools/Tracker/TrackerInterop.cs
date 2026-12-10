using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Tracker;

/// <summary>A microphone for the picker in Settings → Voice.</summary>
public sealed record Microphone(string Id, string Label);

/// <summary>v1.15.0: where a popover goes, in px inside the scrolling view.</summary>
public sealed record PopoverAnchor(int Left, int Top);

/// <summary>The only C# that talks to <c>wwwroot/js/tracker.js</c>: recording, clipboard, focus, layout, level meter.</summary>
// DEV NOTE: scoped (one per browser tab), like ShellInterop. The JS module is imported lazily on first use, which
// can only happen after the first interactive render.
public sealed class TrackerInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/js/tracker.js";

    /// <summary>Longest recording read back: 2:00 at 16 kHz float32 is 7.7 MB; leave room.</summary>
    private const long MaxAudioBytes = 16 * 1024 * 1024;

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    public async Task InitAsync<T>(DotNetObjectReference<T> callbacks)
        where T : class =>
        await (await Module).InvokeVoidAsync("init", callbacks);

    /// <summary>Starts the microphone; returns its name. Throws <see cref="JSException"/> with a readable message when it cannot.</summary>
    public async Task<string> StartRecordingAsync(string? deviceId) =>
        await (await Module).InvokeAsync<string>("startRecording", deviceId ?? "");

    public async Task HoldMicAsync() => await (await Module).InvokeVoidAsync("holdMic");

    public async Task StopRecordingAsync() => await (await Module).InvokeVoidAsync("stopRecording");

    public async Task CancelRecordingAsync() => await (await Module).InvokeVoidAsync("cancelRecording");

    /// <summary>Removes the page's key and pointer listeners and stops any recording (the page is going away).</summary>
    public async Task DetachAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("dispose");
        }
    }

    /// <summary>The finished recording as 16 kHz mono float32 samples.</summary>
    // DEV NOTE: SignalR messages from the browser are capped at 32 KB, so the audio is pulled as a stream
    // (IJSStreamReference, chunked under the hood) — the same technique CodeEditor uses for long texts. The bytes are
    // reinterpreted as floats without copying each sample (MemoryMarshal.Cast, Go: an unsafe slice cast).
    public async Task<float[]> TakeAudioAsync()
    {
        await using var reference = await (await Module).InvokeAsync<IJSStreamReference>("takeAudio");
        await using var stream = await reference.OpenReadStreamAsync(MaxAudioBytes);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)).ToArray();
    }

    public async Task<bool> FocusAsync(string selector) => await (await Module).InvokeAsync<bool>("focus", selector);

    /// <summary>Focuses the Assistant's text box (or the transcript while reviewing) without scrolling the page.</summary>
    public async Task<bool> FocusComposerAsync() => await (await Module).InvokeAsync<bool>("focusComposer");

    /// <summary>True in the narrow layout (≤ 860 px), where the Assistant is a drawer.</summary>
    public async Task<bool> IsNarrowAsync() => await (await Module).InvokeAsync<bool>("isNarrow");

    public async Task ScrollIntoViewAsync(string selector) => await (await Module).InvokeVoidAsync("scrollIntoView", selector);

    public async Task<string> ReadTextAsync(string selector) => await (await Module).InvokeAsync<string>("readText", selector);

    /// <summary>v1.15.0: true right after "G then T" showed Today (so its T is not also "Edit time").</summary>
    public async Task<bool> WasGoToTodayAsync() => await (await Module).InvokeAsync<bool>("wasGoToToday");

    /// <summary>v1.15.0: position for a popover of <paramref name="width"/> px under the element, or null.</summary>
    public async Task<PopoverAnchor?> PopoverAnchorAsync(string selector, int width) =>
        await (await Module).InvokeAsync<PopoverAnchor?>("popoverAnchor", selector, width);

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    public async Task<IReadOnlyList<Microphone>> ListMicrophonesAsync() =>
        await (await Module).InvokeAsync<Microphone[]>("listMicrophones");

    public async Task<string> StartLevelMeterAsync(string? deviceId, string selector, int seconds) =>
        await (await Module).InvokeAsync<string>("startLevelMeter", deviceId ?? "", selector, seconds);

    public async Task StopLevelMeterAsync()
    {
        if (_module is not null)
        {
            await (await Module).InvokeVoidAsync("stopLevelMeter");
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
