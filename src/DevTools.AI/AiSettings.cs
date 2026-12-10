using DevTools.Core.Settings;

namespace DevTools.AI;

/// <summary>The AI providers the tracker can use. Order = order of the cards in Settings.</summary>
// DEV NOTE: the default provider is saved as this enum's integer (System.Text.Json's default for enums), like a Go
// iota constant written to disk. New members go at the END, or a saved "2" would suddenly mean something else.
public enum AiProvider
{
    Claude,
    OpenAI,
    AzureFoundry,

    /// <summary>Any OpenAI-compatible server on this machine: Ollama, LM Studio, llama.cpp, vLLM…</summary>
    Local,
}

/// <summary>
/// Everything needed to call one provider. The key is only read when a call is made. <c>Endpoint</c> is for
/// Azure AI Foundry (<c>https://&lt;resource&gt;.services.ai.azure.com/openai/v1</c>) and local servers
/// (<c>http://127.0.0.1:11434/v1</c>). A local server's key may be empty. <c>Thinking</c> is for local models and
/// OpenAI (<see cref="AiProviders.HasThinkingSwitch"/>): false asks the model to answer without reasoning first (faster,
/// less accurate on multi-part captures); for OpenAI, true also means the Responses API instead of Chat Completions.
/// </summary>
public sealed record AiProviderConfig(AiProvider Provider, string Model, string ApiKey, string? Endpoint = null, bool Thinking = true)
{
    // DEV NOTE: records generate ToString() from every property, which would print the key into a log line.
    // Overriding it keeps the key out of logs and debugger tooltips.
    public override string ToString() => $"{AiProviders.Name(Provider)} · {Model}";
}

/// <summary>What Settings and the tracker show for one provider (never the key itself).</summary>
public sealed record AiProviderStatus(AiProvider Provider, string Model, string? Endpoint, bool HasKey, bool IsDefault, bool Thinking = true)
{
    /// <summary>A key (unless the provider needs none), a model ID and, where needed, an endpoint: calls can be made.</summary>
    public bool IsReady =>
        (HasKey || !AiProviders.RequiresKey(Provider))
        && Model.Length > 0
        && (!AiProviders.NeedsEndpoint(Provider) || !string.IsNullOrWhiteSpace(Endpoint));
}

/// <summary>A one-click endpoint for a well-known local server.</summary>
public sealed record LocalServerPreset(string Name, string Endpoint);

/// <summary>Display names and model suggestions. No model ID is ever required to be one of these.</summary>
public static class AiProviders
{
    public static IReadOnlyList<AiProvider> All { get; } = Enum.GetValues<AiProvider>();

    /// <summary>Default endpoints of the local servers people use most. Any other OpenAI-compatible URL works too.</summary>
    public static IReadOnlyList<LocalServerPreset> LocalPresets { get; } =
    [
        new("Ollama", "http://127.0.0.1:11434/v1"),
        new("LM Studio", "http://127.0.0.1:1234/v1"),
    ];

    public static string Name(AiProvider provider) => provider switch
    {
        AiProvider.Claude => "Claude",
        AiProvider.OpenAI => "OpenAI",
        AiProvider.AzureFoundry => "Azure AI Foundry",
        AiProvider.Local => "Local model",
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    /// <summary>
    /// An example ID for the model field's placeholder. Only an example: the suggestion list holds the models the
    /// provider reports (<see cref="ModelCatalog"/>). Null for Azure, where the field takes a deployment name.
    /// </summary>
    public static string? ExampleModel(AiProvider provider) => provider switch
    {
        AiProvider.Claude => "claude-sonnet-5-5",
        AiProvider.OpenAI => "gpt-5.1",
        AiProvider.Local => "qwen3:8b",
        _ => null,
    };

    public static string KeyPrefix(AiProvider provider) => provider switch
    {
        AiProvider.Claude => "sk-ant-…",
        AiProvider.OpenAI => "sk-…",
        AiProvider.Local => "Only if the server asks for one",
        _ => "Paste key",
    };

    /// <summary>Local servers usually run without a key; cloud providers always need one.</summary>
    public static bool RequiresKey(AiProvider provider) => provider != AiProvider.Local;

    /// <summary>The providers whose Settings card has the "think before answering" switch.</summary>
    public static bool HasThinkingSwitch(AiProvider provider) => provider is AiProvider.Local or AiProvider.OpenAI;

    /// <summary>Azure and local servers are reached at a URL the user gives.</summary>
    public static bool NeedsEndpoint(AiProvider provider) => provider is AiProvider.AzureFoundry or AiProvider.Local;

    /// <summary>
    /// How long one capture (all tool-calling rounds) may take. A local model can need a minute just to load into
    /// memory on its first request, so it gets more time than a cloud API.
    /// </summary>
    public static TimeSpan Timeout(AiProvider provider) =>
        provider == AiProvider.Local ? TimeSpan.FromSeconds(180) : TimeSpan.FromSeconds(60);

    /// <summary>How long Settings → Test connection waits.</summary>
    public static TimeSpan TestTimeout(AiProvider provider) =>
        provider == AiProvider.Local ? TimeSpan.FromSeconds(120) : TimeSpan.FromSeconds(30);
}

/// <summary>
/// Provider choice, model IDs and endpoints (in <see cref="ISettingsStore"/>) and API keys (in <see cref="ISecretStore"/>).
/// </summary>
public sealed class AiSettings(ISettingsStore settings, ISecretStore secrets)
{
    public const string DefaultProviderKey = "ai.defaultProvider";

    /// <summary>Raised when a key, model, endpoint or the default changes, so chips and status bars refresh.</summary>
    public event Action? Changed;

    public static string ModelKey(AiProvider p) => $"ai.{Id(p)}.model";

    public static string EndpointKey(AiProvider p) => $"ai.{Id(p)}.endpoint";

    public static string SecretKey(AiProvider p) => $"ai.{Id(p)}.apiKey";

    /// <summary>Local model and OpenAI: let the model think before answering (default on).</summary>
    public static string ThinkingKey(AiProvider p) => $"ai.{Id(p)}.thinking";

    public async Task<IReadOnlyList<AiProviderStatus>> GetAllAsync(CancellationToken ct = default)
    {
        var defaultProvider = await settings.GetAsync(DefaultProviderKey, AiProvider.Claude, ct);
        var list = new List<AiProviderStatus>();
        foreach (var provider in AiProviders.All)
        {
            list.Add(new AiProviderStatus(
                provider,
                await settings.GetAsync(ModelKey(provider), "", ct),
                await settings.GetAsync<string?>(EndpointKey(provider), null, ct),
                !string.IsNullOrEmpty(await secrets.GetAsync(SecretKey(provider), ct)),
                provider == defaultProvider,
                await settings.GetAsync(ThinkingKey(provider), true, ct)));
        }

        // The saved default (Claude until the user picks one) may have no key while another provider is fully set up,
        // e.g. only a local model was configured. Then the first ready provider acts as the default, so captures use
        // it and the Settings badge says so, instead of AI silently staying off. Clicking "Make default" still wins.
        if (!list.Any(p => p.IsDefault && p.IsReady) && list.FindIndex(p => p.IsReady) is var ready and >= 0)
        {
            // DEV NOTE: `with` copies a record with some properties changed (TS: `{ ...p, isDefault: true }`).
            for (var i = 0; i < list.Count; i++)
            {
                list[i] = list[i] with { IsDefault = i == ready };
            }
        }

        return list;
    }

    /// <summary>The default provider (or, if it is not set up, the first one that is), otherwise null ("No AI provider").</summary>
    public async Task<AiProviderStatus?> GetActiveAsync(CancellationToken ct = default) =>
        (await GetAllAsync(ct)).FirstOrDefault(p => p.IsDefault && p.IsReady);

    /// <summary>The full config (with the key) for a call, or null when the provider is not ready.</summary>
    public async Task<AiProviderConfig?> GetConfigAsync(AiProvider provider, CancellationToken ct = default)
    {
        var status = (await GetAllAsync(ct)).First(p => p.Provider == provider);
        var key = await secrets.GetAsync(SecretKey(provider), ct);
        if (key is null && !AiProviders.RequiresKey(provider))
        {
            key = ""; // a local server without auth
        }

        return status.IsReady && key is not null ? new AiProviderConfig(provider, status.Model, key, status.Endpoint, status.Thinking) : null;
    }

    /// <summary>The saved key, for calls made outside a capture (listing a local server's models). Never shown in the UI.</summary>
    public Task<string?> GetKeyAsync(AiProvider provider, CancellationToken ct = default) => secrets.GetAsync(SecretKey(provider), ct);

    public async Task SetDefaultAsync(AiProvider provider, CancellationToken ct = default)
    {
        await settings.SetAsync(DefaultProviderKey, provider, ct);
        Changed?.Invoke();
    }

    public async Task SetThinkingAsync(AiProvider provider, bool thinking, CancellationToken ct = default)
    {
        await settings.SetAsync(ThinkingKey(provider), thinking, ct);
        Changed?.Invoke();
    }

    public async Task SetModelAsync(AiProvider provider, string model, CancellationToken ct = default)
    {
        await settings.SetAsync(ModelKey(provider), model.Trim(), ct);
        Changed?.Invoke();
    }

    public async Task SetEndpointAsync(AiProvider provider, string? endpoint, CancellationToken ct = default)
    {
        await settings.SetAsync(EndpointKey(provider), string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim(), ct);
        Changed?.Invoke();
    }

    public async Task SetKeyAsync(AiProvider provider, string key, CancellationToken ct = default)
    {
        await secrets.SetAsync(SecretKey(provider), key.Trim(), ct);
        Changed?.Invoke();
    }

    public async Task RemoveKeyAsync(AiProvider provider, CancellationToken ct = default)
    {
        await secrets.DeleteAsync(SecretKey(provider), ct);
        Changed?.Invoke();
    }

    private static string Id(AiProvider p) => p switch
    {
        AiProvider.Claude => "claude",
        AiProvider.OpenAI => "openai",
        AiProvider.AzureFoundry => "azure",
        AiProvider.Local => "local",
        _ => throw new ArgumentOutOfRangeException(nameof(p)),
    };
}
