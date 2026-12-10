using DevTools.AI.Voice;
using DevTools.Core.Tracker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.AI;

/// <summary>DI registrations for the Daily Tracker's services: tracker logic, AI providers, captures and voice.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the tracker. <paramref name="voice"/> says where Whisper models are stored (the host passes <c>&lt;data dir&gt;/whisper</c>).</summary>
    public static IServiceCollection AddDevToolsTracker(this IServiceCollection services, VoiceOptions voice)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TrackerService>();

        // AI: settings + keys, the provider factory (tests and the Playwright run register a fake first), captures.
        services.TryAddSingleton<AiSettings>();
        services.TryAddSingleton<IChatClientFactory, ChatClientFactory>();
        services.TryAddSingleton<ConnectionTester>();
        services.AddHttpClient(ModelCatalog.HttpClientName);
        services.TryAddSingleton<ModelCatalog>();
        services.TryAddSingleton<CaptureQueue>();
        services.TryAddSingleton<CaptureService>();
        services.AddHostedService<CaptureWorker>();

        // v1.15.0: Doing items from earlier days move to today at startup and at local midnight.
        services.AddHostedService<TrackerDayWorker>();

        // Voice: models on disk, the loaded Whisper model, and the transcription queue.
        services.TryAddSingleton(voice);
        services.AddHttpClient(WhisperModelManager.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan);
        services.TryAddSingleton<WhisperModelManager>();
        services.TryAddSingleton<WhisperTranscriber>();
        services.TryAddSingleton<ITranscriber>(sp => sp.GetRequiredService<WhisperTranscriber>());
        services.TryAddSingleton<IVoice>(sp => sp.GetRequiredService<WhisperTranscriber>());
        services.TryAddSingleton<TranscriptionQueue>();
        services.AddHostedService<TranscriptionWorker>();
        return services;
    }
}
