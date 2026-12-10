using System.Text;
using DevTools.Core.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DevTools.UI.Editor;

/// <summary>The ids <c>createDiff</c> returns: the diff editor, and each of its two sides.</summary>
public sealed record DiffEditorIds(int Id, int OriginalId, int ModifiedId);

/// <summary>Called by <c>codeEditor.js</c> when the user changed an editor's text (after the debounce).</summary>
// DEV NOTE: JS can only call .NET methods marked [JSInvokable], on an object it got as a DotNetObjectReference
// (a handle; the object itself stays on the server). Wrapping a delegate keeps that attribute off the components.
public sealed class EditorCallbacks(Func<int, string?, Task> onChanged, Func<int, int, int, Task>? onCursor = null, Func<int, Task>? onReplaced = null,
    Func<int, int, Task>? onDiffRequested = null, Func<int, int, bool, Task>? onDiffApplied = null)
{
    /// <param name="editorId">Which editor (a diff editor has two).</param>
    /// <param name="value">The text, or null when it is too long to send inline; then read it with <see cref="EditorInterop.ReadValueAsync"/>.</param>
    /// <param name="length">Length of the text in characters.</param>
    [JSInvokable]
    public Task OnEditorChanged(int editorId, string? value, int length) => onChanged(editorId, value);

    /// <summary>The caret moved (sent only when the editor was created with cursor reporting, throttled).</summary>
    [JSInvokable]
    public Task OnCursorChanged(int editorId, int line, int column) => onCursor?.Invoke(editorId, line, column) ?? Task.CompletedTask;

    /// <summary>
    /// One user edit replaced the whole text (select all, then type, paste or delete). Sent at once, before the
    /// debounced <see cref="OnEditorChanged"/>, and only when the editor was created with replace reporting.
    /// Undo and redo do not count.
    /// </summary>
    [JSInvokable]
    public Task OnEditorReplaced(int editorId) => onReplaced?.Invoke(editorId) ?? Task.CompletedTask;

    /// <summary>
    /// A diff editor created with a custom diff needs the diff of its current texts; answer with
    /// <see cref="EditorInterop.SetDiffAsync"/> and the same <paramref name="request"/> number.
    /// </summary>
    [JSInvokable]
    public Task OnDiffRequested(int diffId, int request) => onDiffRequested?.Invoke(diffId, request) ?? Task.CompletedTask;

    /// <summary>A » / « button in a diff editor's gutter applied change <paramref name="index"/> to the other side.</summary>
    [JSInvokable]
    public Task OnDiffApplied(int diffId, int index, bool toRight) => onDiffApplied?.Invoke(diffId, index, toRight) ?? Task.CompletedTask;
}

/// <summary>
/// The only place that talks to <c>codeEditor.js</c> (Monaco). One instance per browser tab; every editor on the
/// page shares the module.
/// </summary>
public sealed class EditorInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/devtools-ui/dist/codeEditor.js";

    /// <summary>Largest text read back from an editor (UTF-8 bytes). Tool state stops at 10 MB; this leaves room.</summary>
    public const long MaxValueBytes = 64L * 1024 * 1024;

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    public async Task<int> CreateAsync(ElementReference host, DotNetObjectReference<EditorCallbacks> callbacks, KeyPlatform platform,
        string value, string language, bool readOnly, int fontSize, string? ariaLabel, int? debounceMs = null, bool reportCursor = false,
        bool reportReplace = false, bool wordWrap = false, bool singleLine = false, string? placeholder = null) =>
        await (await Module).InvokeAsync<int>("create", host, callbacks, new
        {
            platform = PlatformName(platform),
            value,
            language,
            readOnly,
            fontSize,
            ariaLabel,
            debounceMs,
            reportCursor,
            reportReplace,
            wordWrap,
            singleLine,
            placeholder,
        });

    /// <summary>
    /// Creates a Monaco diff editor. <c>customDiff</c> asks .NET for every diff
    /// (<see cref="EditorCallbacks.OnDiffRequested"/>) instead of Monaco's own; <c>hideUnchanged</c> collapses unchanged
    /// regions, keeping <c>contextLines</c> around each change.
    /// </summary>
    public async Task<DiffEditorIds> CreateDiffAsync(ElementReference host, DotNetObjectReference<EditorCallbacks> callbacks, KeyPlatform platform,
        string original, string modified, string language, bool readOnly, int fontSize, bool sideBySide,
        bool customDiff = false, bool hideUnchanged = false, int contextLines = 3, bool reportCursor = false, int? debounceMs = null) =>
        await (await Module).InvokeAsync<DiffEditorIds>("createDiff", host, callbacks, new
        {
            platform = PlatformName(platform),
            original,
            modified,
            language,
            readOnly,
            fontSize,
            sideBySide,
            customDiff,
            hideUnchanged,
            contextLines,
            reportCursor,
            debounceMs,
        });

    public async Task SetValueAsync(int id, string value) =>
        await (await Module).InvokeVoidAsync("setValue", id, value);

    /// <summary>
    /// Reads an editor's full text as a stream. Used for long texts: one SignalR message from the browser is
    /// capped at 32 KB, while a stream is sent in chunks.
    /// </summary>
    // DEV NOTE: the JS function returns a Uint8Array; asking for IJSStreamReference makes Blazor send it as a
    // stream instead of a JSON value — like piping a fetch() body instead of awaiting res.json().
    public async Task<string> ReadValueAsync(int id, CancellationToken ct = default)
    {
        var reference = await (await Module).InvokeAsync<IJSStreamReference>("getValueBytes", ct, id);
        await using var _ = reference;
        await using var stream = await reference.OpenReadStreamAsync(MaxValueBytes, ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    /// <summary>Changes the language, read-only flag, font size and/or soft wrap; null leaves a setting as it is.</summary>
    public async Task UpdateAsync(int id, string? language = null, bool? readOnly = null, int? fontSize = null, bool? wordWrap = null) =>
        await (await Module).InvokeVoidAsync("update", id, new { language, readOnly, fontSize, wordWrap });

    public async Task UpdateDiffAsync(int id, string? language = null, bool? readOnly = null, int? fontSize = null,
        bool? sideBySide = null, bool? hideUnchanged = null, int? contextLines = null) =>
        await (await Module).InvokeVoidAsync("updateDiff", id, new { language, readOnly, fontSize, sideBySide, hideUnchanged, contextLines });

    /// <summary>Answers an <see cref="EditorCallbacks.OnDiffRequested"/> (payload built by <see cref="DiffPayload"/>).</summary>
    public async Task SetDiffAsync(int id, DiffPayload payload) =>
        await (await Module).InvokeVoidAsync("setDiff", id, payload);

    /// <summary>Makes the diff editor ask for its diff again (an ignore option changed; the texts did not).</summary>
    public async Task RefreshDiffAsync(int id) =>
        await (await Module).InvokeVoidAsync("refreshDiff", id);

    /// <summary>Marks a change as current (accent bar) and scrolls both sides to it.</summary>
    public async Task RevealDiffChangeAsync(int id, int index) =>
        await (await Module).InvokeVoidAsync("revealDiffChange", id, index);

    /// <summary>Scrolls both sides of a diff editor to 1-based lines.</summary>
    public async Task RevealDiffLinesAsync(int id, int leftLine, int rightLine) =>
        await (await Module).InvokeVoidAsync("revealDiffLines", id, leftLine, rightLine);

    /// <summary>
    /// Copies change <c>index</c> to the other side as one undoable edit there. False when there is no such change.
    /// <c>block</c> is the change as <c>[left, leftCount, right, rightCount]</c> (1-based lines) when .NET has it;
    /// null uses the browser's copy from the last diff Monaco drew.
    /// </summary>
    public async Task<bool> ApplyDiffChangeAsync(int id, int index, bool toRight, int[]? block = null) =>
        await (await Module).InvokeAsync<bool>("applyDiffChange", id, index, toRight, block);

    /// <summary>Focuses "left", "right" or the "other" side of a diff editor.</summary>
    public async Task FocusDiffSideAsync(int id, string side) =>
        await (await Module).InvokeVoidAsync("focusDiffSide", id, side);

    public async Task SetMarkersAsync(int id, IReadOnlyList<EditorMarker> markers) =>
        await (await Module).InvokeVoidAsync("setMarkers", id, markers.Select(m => new
        {
            line = m.Line,
            column = m.Column,
            endLine = m.EndLine,
            endColumn = m.EndColumn,
            message = m.Message,
            severity = m.Severity.ToString().ToLowerInvariant(),
            inline = m.Inline,
        }).ToList());

    public async Task SetHighlightsAsync(int id, IReadOnlyList<EditorHighlight> highlights) =>
        await (await Module).InvokeVoidAsync("setHighlights", id, Wire(highlights));

    /// <summary>Highlights in a separate decoration layer (see <c>setHighlights</c> in codeEditor.js).</summary>
    public async Task SetHighlightsAsync(int id, IReadOnlyList<EditorHighlight> highlights, string layer) =>
        await (await Module).InvokeVoidAsync("setHighlights", id, Wire(highlights), layer);

    private static List<object> Wire(IReadOnlyList<EditorHighlight> highlights) =>
        highlights.Select(h => (object)new
        {
            line = h.Line,
            column = h.Column,
            endColumn = h.EndColumn,
            className = h.ClassName,
        }).ToList();

    public async Task RevealLineAsync(int id, int line, int column) =>
        await (await Module).InvokeVoidAsync("revealLine", id, line, column);

    /// <summary>Scrolls a 1-based range into view without moving the caret or the focus.</summary>
    public async Task RevealRangeAsync(int id, int line, int column, int endLine, int endColumn) =>
        await (await Module).InvokeVoidAsync("revealRange", id, line, column, endLine, endColumn);

    /// <summary>Inserts a Monaco snippet (<c>(?&lt;${1:name}&gt;${2:…})</c>) at the caret; reported back like typing.</summary>
    public async Task InsertSnippetAsync(int id, string snippet) =>
        await (await Module).InvokeVoidAsync("insertSnippet", id, snippet);

    public async Task FocusAsync(int id) =>
        await (await Module).InvokeVoidAsync("focus", id);

    /// <summary>Inserts text at a 1-based position as one undoable edit; reported back like typing.</summary>
    public async Task InsertTextAsync(int id, int line, int column, string text) =>
        await (await Module).InvokeVoidAsync("insertText", id, line, column, text);

    /// <summary>Replaces the selection (or inserts at the caret) as one undoable edit; reported back like typing.</summary>
    public async Task InsertAtCursorAsync(int id, string text) =>
        await (await Module).InvokeVoidAsync("insertAtCursor", id, text);

    /// <summary>Runs the editor's own Undo (Ctrl/⌘+Z).</summary>
    public async Task UndoAsync(int id) =>
        await (await Module).InvokeVoidAsync("undo", id);

    /// <summary>The caret right now as <c>[line, column]</c>, or null; not throttled like the cursor callback.</summary>
    public async Task<int[]?> GetPositionAsync(int id) =>
        await (await Module).InvokeAsync<int[]?>("getPosition", id);

    /// <summary>True when the user's last edit was not reported yet (still debouncing); cancels that report.</summary>
    public async Task<bool> TakePendingAsync(int id) =>
        await (await Module).InvokeAsync<bool>("takePending", id);

    public async Task DisposeEditorAsync(int id) =>
        await (await Module).InvokeVoidAsync("dispose", id);

    public async Task DisposeDiffAsync(int id) =>
        await (await Module).InvokeVoidAsync("disposeDiff", id);

    private static string PlatformName(KeyPlatform platform) => platform == KeyPlatform.Mac ? "mac" : "win";

    public async ValueTask DisposeAsync()
    {
        if (_module is null)
        {
            return;
        }

        try
        {
            await (await _module).DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The tab is already gone; nothing to release in the browser.
        }
    }
}
