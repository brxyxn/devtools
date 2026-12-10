namespace DevTools.Core.Storage;

/// <summary>
/// Per-tool working state (last input, options) that survives navigation and restarts. Callers debounce writes
/// (about 500 ms after the last change).
/// </summary>
public interface IToolStateStore
{
    /// <summary>Largest value kept, measured as UTF-8 JSON. Bigger inputs are not persisted and the tool says so.</summary>
    // DEV NOTE: since C# 8 an interface can hold constants and other static members, so the limit sits next to the
    // contract it belongs to: callers write IToolStateStore.MaxValueBytes.
    const int MaxValueBytes = 10 * 1024 * 1024;

    /// <summary>The stored value, or <c>default</c> (null for reference types) when missing or not readable as <typeparamref name="T"/>.</summary>
    Task<T?> GetAsync<T>(string toolId, string key, CancellationToken ct = default);

    /// <summary>
    /// Stores <paramref name="value"/> as JSON. Returns false when it is larger than <see cref="MaxValueBytes"/>; then
    /// nothing is written and any older value for the key is removed, so a stale input is never restored.
    /// </summary>
    // DEV NOTE: Task<bool> is the async version of Go's `ok` result: `if (!await store.SetAsync(...))`.
    Task<bool> SetAsync<T>(string toolId, string key, T value, CancellationToken ct = default);

    /// <summary>Removes one key (for example after Clear). Does nothing when it does not exist.</summary>
    Task DeleteAsync(string toolId, string key, CancellationToken ct = default);
}
