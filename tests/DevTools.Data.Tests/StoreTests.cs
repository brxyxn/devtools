using DevTools.Core.Settings;
using DevTools.Core.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevTools.Data.Tests;

public sealed class SqliteSettingsStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestDatabase _db = new();
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
    private readonly SqliteSettingsStore _store;

    public SqliteSettingsStoreTests() => _store = new SqliteSettingsStore(_db, _clock);

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Returns_the_fallback_until_a_value_is_set_then_the_latest_value()
    {
        Assert.Equal(ThemePreference.Dark, await _store.GetAsync(SettingKeys.Theme, ThemePreference.Dark, Ct));

        await _store.SetAsync(SettingKeys.Theme, ThemePreference.System, Ct);
        await _store.SetAsync(SettingKeys.Theme, ThemePreference.Light, Ct);

        Assert.Equal(ThemePreference.Light, await _store.GetAsync(SettingKeys.Theme, ThemePreference.Dark, Ct));
    }

    [Fact]
    public async Task Falls_back_when_the_stored_shape_does_not_fit()
    {
        await _store.SetAsync("size", "not a number", Ct);

        Assert.Equal(13, await _store.GetAsync("size", 13, Ct));
    }

    [Fact]
    public async Task Stores_json_with_a_utc_timestamp()
    {
        await _store.SetAsync(SettingKeys.SidebarCollapsed, true, Ct);
        _clock.Now = _clock.Now.AddMinutes(5);
        await _store.SetAsync(SettingKeys.SidebarCollapsed, false, Ct);

        await using var db = _db.CreateDbContext();
        var row = await db.Settings.SingleAsync(Ct);
        Assert.Equal("false", row.JsonValue);
        Assert.Equal(new DateTime(2026, 12, 2, 10, 5, 0, DateTimeKind.Utc), row.UpdatedUtc);
        Assert.Equal(DateTimeKind.Utc, row.UpdatedUtc.Kind);
    }
}

public sealed class SqliteToolStateStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestDatabase _db = new();
    private readonly SqliteToolStateStore _store;

    public SqliteToolStateStoreTests() => _store = new SqliteToolStateStore(_db, TimeProvider.System);

    public void Dispose() => _db.Dispose();

    // DEV NOTE: a record gives value equality for free, so Assert.Equal compares the fields (Go: comparing structs with ==).
    private sealed record Options(string Mode, int Indent);

    [Fact]
    public async Task Round_trips_values_per_tool_and_key()
    {
        Assert.True(await _store.SetAsync("json-minifier", "options", new Options("pretty", 2), Ct));
        Assert.True(await _store.SetAsync("json-minifier", "input", "{\"a\":1}", Ct));
        Assert.True(await _store.SetAsync("base64", "input", "aGk=", Ct));

        Assert.Equal(new Options("pretty", 2), await _store.GetAsync<Options>("json-minifier", "options", Ct));
        Assert.Equal("{\"a\":1}", await _store.GetAsync<string>("json-minifier", "input", Ct));
        Assert.Equal("aGk=", await _store.GetAsync<string>("base64", "input", Ct));
        Assert.Null(await _store.GetAsync<string>("uuid", "input", Ct));
    }

    [Fact]
    public async Task Refuses_values_over_10_MB_and_drops_the_older_value()
    {
        await _store.SetAsync("diff", "left", "small", Ct);

        var huge = new string('x', IToolStateStore.MaxValueBytes);
        Assert.False(await _store.SetAsync("diff", "left", huge, Ct));

        Assert.Null(await _store.GetAsync<string>("diff", "left", Ct));
    }

    [Fact]
    public async Task Delete_removes_only_that_key()
    {
        await _store.SetAsync("regex", "pattern", "a+", Ct);
        await _store.SetAsync("regex", "flags", "gi", Ct);

        await _store.DeleteAsync("regex", "pattern", Ct);

        Assert.Null(await _store.GetAsync<string>("regex", "pattern", Ct));
        Assert.Equal("gi", await _store.GetAsync<string>("regex", "flags", Ct));
    }
}

public sealed class SqliteSecretStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    // DEV NOTE: EphemeralDataProtectionProvider keeps its keys in memory only: perfect for tests, and two instances
    // never share keys, which simulates a lost key ring.
    private SqliteSecretStore NewStore(IDataProtectionProvider? keys = null) =>
        new(_db, keys ?? new EphemeralDataProtectionProvider(), TimeProvider.System, NullLogger<SqliteSecretStore>.Instance);

    [Fact]
    public async Task Round_trips_and_never_stores_the_plain_value()
    {
        var store = NewStore();
        await store.SetAsync("updates.githubToken", "ghp_example123", Ct);

        Assert.Equal("ghp_example123", await store.GetAsync("updates.githubToken", Ct));

        await using var db = _db.CreateDbContext();
        var row = await db.Secrets.SingleAsync(Ct);
        Assert.DoesNotContain("ghp_example123", row.ProtectedValue);
    }

    [Fact]
    public async Task Is_missing_when_the_key_ring_changed()
    {
        await NewStore().SetAsync("ai.openai", "sk-example", Ct);

        Assert.Null(await NewStore().GetAsync("ai.openai", Ct));
    }

    [Fact]
    public async Task Delete_removes_the_secret()
    {
        var store = NewStore();
        await store.SetAsync("ai.openai", "sk-example", Ct);

        await store.DeleteAsync("ai.openai", Ct);

        Assert.Null(await store.GetAsync("ai.openai", Ct));
    }
}
