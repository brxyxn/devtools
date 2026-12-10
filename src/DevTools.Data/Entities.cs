namespace DevTools.Data;

// DEV NOTE: EF Core entities are plain classes; each one is a table row, like a Go struct with `db:"..."` tags,
// except the mapping (table names, keys, lengths) is configured in DevToolsDbContext.OnModelCreating instead of
// with tags. `required` means object initializers must set the property: `new Setting { Key = "…", … }`
// fails to compile without it, which catches forgotten columns early.

/// <summary>One app setting (<see cref="Core.Settings.ISettingsStore"/>), as JSON.</summary>
public sealed class Setting
{
    public required string Key { get; set; }
    public required string JsonValue { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One piece of a tool's saved state (<see cref="Core.Storage.IToolStateStore"/>), as JSON.</summary>
public sealed class ToolState
{
    public required string ToolId { get; set; }
    public required string Key { get; set; }
    public required string JsonValue { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One encrypted secret (<see cref="Core.Settings.ISecretStore"/>): Data Protection output, base64 text.</summary>
public sealed class Secret
{
    public required string Key { get; set; }
    public required string ProtectedValue { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
