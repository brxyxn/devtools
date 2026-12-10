using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevTools.Core.Settings;
using DevTools.Core.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DevTools.Data;

// DEV NOTE: the stores are singletons used by every browser tab at once, so they never keep a DbContext. Each
// call creates one from the factory, does one query, and disposes it (`await using` = Go's `defer db.Close()`,
// for an object whose Close is async).
//
// Writes are SQLite "upserts" (INSERT … ON CONFLICT DO UPDATE): one atomic statement, so two tabs saving the
// same new key at the same moment cannot both try to INSERT it. EF Core has no upsert in LINQ, so it is raw SQL.
// ExecuteSqlAsync takes an *interpolated string* and turns every {value} into a SQL parameter — it looks like
// string concatenation but is injection-safe (like Go's db.Exec("… ?", v), with the placeholders written inline).

/// <summary><see cref="ISettingsStore"/> on the SQLite <c>Setting</c> table.</summary>
public sealed class SqliteSettingsStore(IDbContextFactory<DevToolsDbContext> dbFactory, TimeProvider clock) : ISettingsStore
{
    public async Task<T> GetAsync<T>(string key, T fallback, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // DEV NOTE: AsNoTracking skips EF's change tracking (we never modify the result). Select(...) makes EF
        // fetch only that column: SELECT "JsonValue" FROM "Setting" WHERE "Key" = @key LIMIT 1.
        var json = await db.Settings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.JsonValue)
            .FirstOrDefaultAsync(ct);

        return Json.TryRead(json, out T? value) && value is not null ? value : fallback;
    }

    public async Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(value);
        var now = clock.GetUtcNow().UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Setting" ("Key", "JsonValue", "UpdatedUtc") VALUES ({key}, {json}, {now})
            ON CONFLICT ("Key") DO UPDATE SET "JsonValue" = excluded."JsonValue", "UpdatedUtc" = excluded."UpdatedUtc"
            """,
            ct);
    }
}

/// <summary><see cref="IToolStateStore"/> on the SQLite <c>ToolState</c> table.</summary>
public sealed class SqliteToolStateStore(IDbContextFactory<DevToolsDbContext> dbFactory, TimeProvider clock) : IToolStateStore
{
    public async Task<T?> GetAsync<T>(string toolId, string key, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ToolStates.AsNoTracking()
            .Where(s => s.ToolId == toolId && s.Key == key)
            .Select(s => s.JsonValue)
            .FirstOrDefaultAsync(ct);

        return Json.TryRead(json, out T? value) ? value : default;
    }

    public async Task<bool> SetAsync<T>(string toolId, string key, T value, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(value);
        if (Encoding.UTF8.GetByteCount(json) > IToolStateStore.MaxValueBytes)
        {
            await DeleteAsync(toolId, key, ct);
            return false;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "ToolState" ("ToolId", "Key", "JsonValue", "UpdatedUtc") VALUES ({toolId}, {key}, {json}, {now})
            ON CONFLICT ("ToolId", "Key") DO UPDATE SET "JsonValue" = excluded."JsonValue", "UpdatedUtc" = excluded."UpdatedUtc"
            """,
            ct);
        return true;
    }

    public async Task DeleteAsync(string toolId, string key, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // DEV NOTE: ExecuteDeleteAsync runs one DELETE … WHERE in SQL without loading the rows first.
        await db.ToolStates.Where(s => s.ToolId == toolId && s.Key == key).ExecuteDeleteAsync(ct);
    }
}

/// <summary><see cref="ISecretStore"/>: Data Protection–encrypted values in the SQLite <c>Secret</c> table.</summary>
// DEV NOTE: IDataProtectionProvider hands out "protectors"; CreateProtector(purpose) derives a key for that purpose
// only, so a value protected for secrets cannot be unprotected by code using another purpose. Protect/Unprotect
// are authenticated encryption (AES + HMAC) with keys from the key ring in <data dir>/keys, which the host sets up
// in AddDevToolsData.
public sealed class SqliteSecretStore(
    IDbContextFactory<DevToolsDbContext> dbFactory,
    IDataProtectionProvider protection,
    TimeProvider clock,
    ILogger<SqliteSecretStore> logger) : ISecretStore
{
    // Changing this string makes every stored secret unreadable, so it carries a version.
    private const string Purpose = "DevTools.Secrets.v1";

    private readonly IDataProtector _protector = protection.CreateProtector(Purpose);

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var stored = await db.Secrets.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.ProtectedValue)
            .FirstOrDefaultAsync(ct);
        if (stored is null)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(stored);
        }
        catch (CryptographicException)
        {
            // Key ring lost or replaced (new machine, deleted folder). The user re-enters the secret.
            // Only the key name is logged, never the value.
            logger.LogWarning("Secret {Key} can no longer be decrypted and is treated as missing", key);
            return null;
        }
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        var protectedValue = _protector.Protect(value);
        var now = clock.GetUtcNow().UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Secret" ("Key", "ProtectedValue", "UpdatedUtc") VALUES ({key}, {protectedValue}, {now})
            ON CONFLICT ("Key") DO UPDATE SET "ProtectedValue" = excluded."ProtectedValue", "UpdatedUtc" = excluded."UpdatedUtc"
            """,
            ct);
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Secrets.Where(s => s.Key == key).ExecuteDeleteAsync(ct);
    }
}

internal static class Json
{
    /// <summary>Reads JSON written by an older version leniently: missing or wrongly shaped values count as absent.</summary>
    public static bool TryRead<T>(string? json, out T? value)
    {
        value = default;
        if (json is null)
        {
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize<T>(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
