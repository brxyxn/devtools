using DevTools.AI.Voice;
using DevTools.Core.Settings;
using DevTools.Core.Tracker;
using DevTools.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DevTools.AI.Tests;

/// <summary>
/// The tracker's real services (as the host registers them) on an in-memory store, a fixed clock and a scripted
/// model, with the capture worker running. Claude is the configured provider unless <c>withKey</c> is false.
/// </summary>
// DEV NOTE: IAsyncDisposable + `await using var h = new TrackerHarness(…)` stops the background worker at the end
// of each test, like `defer h.Close()` in Go.
public sealed class TrackerHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly List<IHostedService> _workers;

    public TrackerHarness(IChatClientFactory model, bool withKey = true, AiProviderConfig? provider = null)
    {
        _factory = model;
        if (withKey)
        {
            // A scripted model by default; the evaluation set passes a real provider config instead.
            provider ??= new AiProviderConfig(AiProvider.Claude, "claude-test", "test-key");
            Settings.Values[AiSettings.DefaultProviderKey] = provider.Provider;
            Settings.Values[AiSettings.ModelKey(provider.Provider)] = provider.Model;
            Settings.Values[AiSettings.EndpointKey(provider.Provider)] = provider.Endpoint;
            Settings.Values[AiSettings.ThinkingKey(provider.Provider)] = provider.Thinking;
            Secrets.Values[AiSettings.SecretKey(provider.Provider)] = provider.ApiKey;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISettingsStore>(Settings);
        services.AddSingleton<ISecretStore>(Secrets);
        services.AddSingleton<ITrackerStore>(Store);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<IChatClientFactory>(model);
        services.AddDevToolsTracker(new VoiceOptions(Path.Combine(Path.GetTempPath(), "devtools-ai-tests-whisper")));
        _services = services.BuildServiceProvider();

        // Only the capture worker: transcription is not part of these tests.
        _workers = [.. _services.GetServices<IHostedService>().OfType<CaptureWorker>()];
        foreach (var worker in _workers)
        {
            worker.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    public InMemoryTrackerStore Store { get; } = new();
    public MemorySettingsStore Settings { get; } = new();
    public MemorySecretStore Secrets { get; } = new();

    /// <summary>Wednesday 2 Dec 2026, 09:00 UTC.</summary>
    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    private readonly IChatClientFactory _factory;

    /// <summary>The scripted model (every test except the evaluation set uses one).</summary>
    public ScriptedChatClientFactory Model => (ScriptedChatClientFactory)_factory;

    public TrackerService Tracker => _services.GetRequiredService<TrackerService>();
    public CaptureService Captures => _services.GetRequiredService<CaptureService>();

    /// <summary>The running capture worker (tests shorten its timeout).</summary>
    public CaptureWorker Worker => (CaptureWorker)_workers[0];

    public Task<CaptureMessage> CaptureAsync(string text, CaptureSource source = CaptureSource.Typed) =>
        Captures.SubmitAndWaitAsync(text, source, TestContext.Current.CancellationToken);

    public async Task<Item> AddAsync(string title, ItemStatus status = ItemStatus.Todo) =>
        (await Tracker.CreateAsync(new NewItem(title, Status: status))).After;

    public async Task<IReadOnlyList<Item>> TodayAsync() => await Tracker.DayAsync(Tracker.Today);

    public async ValueTask DisposeAsync()
    {
        foreach (var worker in _workers)
        {
            await worker.StopAsync(CancellationToken.None);
        }

        await _services.DisposeAsync();
    }
}
