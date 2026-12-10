using DevTools.AI.Voice;

namespace DevTools.E2E;

/// <summary>
/// The voice engine for the browser tests: always ready, nothing to download or load. Without it the first recording
/// downloaded the real 148 MB Whisper model from huggingface.co on every E2E run, then failed to load Whisper's native
/// library on the Linux runner. A transcription returns <see cref="Text"/> (empty: "No speech was recognised").
/// </summary>
// DEV NOTE: one object behind two interfaces, registered twice in DI (AppFixture.ConfigureWebHost): the UI sees
// IVoice, the transcription worker sees ITranscriber. A Go struct satisfies both interfaces the same way, implicitly;
// C# makes you list them after the colon, as a TS class lists `implements A, B`.
public sealed class FakeVoice : IVoice, ITranscriber
{
    /// <summary>What every recording "said".</summary>
    public string Text { get; set; } = "";

    public VoiceReadiness Readiness => VoiceReadiness.Ready;

    public string? Error => null;

    public string? Model => WhisperModelManager.DefaultModel;

    // DEV NOTE: explicit add/remove accessors with empty bodies: the event exists for the interface, but readiness
    // never changes, so nothing is stored (and the compiler does not warn about an event that is never raised).
    public event Action? Changed
    {
        add { }
        remove { }
    }

    public Task PrepareAsync() => Task.CompletedTask;

    public Task<bool> SelectedInstalledAsync() => Task.FromResult(true);

    public Task<Transcript> TranscribeAsync(float[] samples, IProgress<int>? progress, CancellationToken ct = default)
    {
        progress?.Report(100);
        var words = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new TranscriptWord(w, LowConfidence: false)).ToList();
        var audio = TimeSpan.FromSeconds(samples.Length / (double)WhisperTranscriber.SampleRate);
        return Task.FromResult(new Transcript(Text, words, audio, WhisperModelManager.DefaultModel, "en", TimeSpan.Zero));
    }
}
