namespace DevTools.Core.Settings;

/// <summary>
/// API keys and tokens, encrypted at rest. Values never appear in logs and are only read by the code that sends
/// them to their service.
/// </summary>
/// <remarks>
/// v0.1.0 encrypts with ASP.NET Core Data Protection and stores the result in the SQLite <c>Secret</c> table. The
/// key ring is protected by DPAPI on Windows only; on macOS and Docker treat this as obfuscation until an OS
/// keychain store replaces it (see ARCHITECTURE.md → Secrets).
/// </remarks>
public interface ISecretStore
{
    /// <summary>The secret, or null when it is missing or can no longer be decrypted (for example, the key ring was deleted).</summary>
    Task<string?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Encrypts and stores <paramref name="value"/>, replacing any previous value.</summary>
    Task SetAsync(string key, string value, CancellationToken ct = default);

    /// <summary>Removes the secret. Does nothing when it does not exist.</summary>
    Task DeleteAsync(string key, CancellationToken ct = default);
}

/// <summary>Secret keys, in one place so typos fail at compile time.</summary>
public static class SecretKeys
{
    /// <summary>
    /// The GitHub token the updater needed while the repository was private. Nothing sets it any more: the update
    /// check deletes a saved one so no unused token stays on the device.
    /// </summary>
    public const string LegacyGitHubToken = "updates.githubToken";
}
