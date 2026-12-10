using DevTools.Core.Settings;

namespace DevTools.Tests.Shared;

/// <summary>Settings in a dictionary (values kept as objects, like the real store's JSON round trip would allow).</summary>
public sealed class MemorySettingsStore : ISettingsStore
{
    public Dictionary<string, object?> Values { get; } = [];

    public Task<T> GetAsync<T>(string key, T fallback, CancellationToken ct = default) =>
        Task.FromResult(Values.TryGetValue(key, out var v) && v is T t ? t : fallback);

    public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        Values[key] = value;
        return Task.CompletedTask;
    }
}
