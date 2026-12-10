using System.Diagnostics;
using System.Threading.Channels;
using DevTools.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Whisper.net;

namespace DevTools.AI.Voice;

/// <summary>A word of the transcript; low-confidence words are underlined in the editable transcript.</summary>
public sealed record TranscriptWord(string Text, bool LowConfidence);

/// <summary>What came out of Whisper. <c>Language</c> is the detected or chosen language code ("en").</summary>
public sealed record Transcript(string Text, IReadOnlyList<TranscriptWord> Words, TimeSpan Audio, string Model, string Language, TimeSpan Elapsed);

/// <summary>Speech to text. v1.0.0 has local Whisper only; cloud transcription (parked, see docs/ROADMAP.md) would go behind this interface.</summary>
public interface ITranscriber
{
    /// <summary>Transcribes <paramref name="samples"/> (16 kHz mono float32 PCM, as the page's AudioWorklet produces it), reporting percent done.</summary>
    Task<Transcript> TranscribeAsync(float[] samples, IProgress<int>? progress, CancellationToken ct = default);
}

/// <summary>What the capture bar shows about voice before recording.</summary>
public enum VoiceReadiness
{
    /// <summary>The model is not on disk yet; the first recording downloads it.</summary>
    NotInstalled,
    Downloading,

    /// <summary>"Preparing voice…": loading the model into memory (seconds; longer on the first run on Apple Silicon).</summary>
    Preparing,
    Ready,
    Failed,
}

/// <summary>
/// The voice engine as the tracker's UI sees it: is it ready, and get it ready. <see cref="WhisperTranscriber"/> is the
/// real one; the browser tests register a fake, so no run downloads a 148 MB model or loads a native library.
/// </summary>
// DEV NOTE: the UI injects this interface, not the class, so a test host can swap the implementation in DI — the same
// move as accepting an interface in a Go constructor instead of a concrete struct, or a TS type instead of a class.
public interface IVoice
{
    VoiceReadiness Readiness { get; }

    /// <summary>Why the last prepare failed (shown in Settings → Voice), or null.</summary>
    string? Error { get; }

    /// <summary>The model currently loaded (or being loaded).</summary>
    string? Model { get; }

    /// <summary>Raised whenever <see cref="Readiness"/> changes (from a background thread).</summary>
    event Action? Changed;

    /// <summary>Makes sure the selected model is downloaded and loaded, without waiting. Safe to call often.</summary>
    Task PrepareAsync();

    /// <summary>Is the selected model on disk? Used to decide whether opening the tracker may load it.</summary>
    Task<bool> SelectedInstalledAsync();
}

/// <summary>
/// Local transcription with Whisper.net. The model is loaded once, in the background (spike 3: the first load on
/// Apple Silicon took 8 s), and kept for every later recording. Nothing leaves the machine.
/// </summary>
public sealed class WhisperTranscriber(WhisperModelManager models, ISettingsStore settings, ILogger<WhisperTranscriber> logger) : ITranscriber, IVoice, IDisposable
{
    public const int SampleRate = 16_000;

    /// <summary>Whisper token probability below this marks the word as low confidence (spec: 0.5).</summary>
    public const float LowConfidence = 0.5f;

    /// <summary>How long <see cref="Dispose"/> waits for a running transcription before leaving the model alone.</summary>
    private static readonly TimeSpan _disposeWait = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _prepareLock = new();
    private WhisperFactory? _factory;
    private string? _loadedModel;
    private Task? _preparing;
    private bool _disposed;

    public VoiceReadiness Readiness { get; private set; } = VoiceReadiness.NotInstalled;

    public string? Error { get; private set; }

    /// <summary>The model currently loaded (or being loaded).</summary>
    public string? Model => _loadedModel;

    public event Action? Changed;

    /// <summary>
    /// Makes sure the selected model is downloaded and loaded, without waiting. Called when the tracker page opens
    /// and when recording starts. Safe to call often.
    /// </summary>
    public Task PrepareAsync()
    {
        // DEV NOTE: System.Threading.Lock (C# 13) is the dedicated lock type; `lock (x) { }` is Go's mu.Lock() +
        // defer mu.Unlock() in one statement. The SemaphoreSlim above is for async code, which `lock` cannot span.
        lock (_prepareLock)
        {
            if (_preparing is { IsCompleted: false })
            {
                return _preparing;
            }

            _preparing = Task.Run(PrepareCoreAsync);
            return _preparing;
        }
    }

    /// <summary>Is the selected model on disk? Used to decide whether recording must first download it.</summary>
    public async Task<bool> SelectedInstalledAsync() => models.IsInstalled(await models.SelectedAsync());

    public async Task<Transcript> TranscribeAsync(float[] samples, IProgress<int>? progress, CancellationToken ct = default)
    {
        await PrepareAsync();
        if (Readiness != VoiceReadiness.Ready || _factory is null)
        {
            throw new InvalidOperationException(Error ?? "Voice is not ready yet.");
        }

        var language = await settings.GetAsync(VoiceSettingKeys.Language, "auto", ct);
        var timer = Stopwatch.StartNew();
        await _gate.WaitAsync(ct);
        try
        {
            // Read under the gate: Dispose (at shutdown) frees and clears the factory under it too.
            var factory = _factory ?? throw new ObjectDisposedException(nameof(WhisperTranscriber));

            // A processor is cheap and not thread-safe: one per recording (spike 3).
            var builder = factory.CreateBuilder()
                .WithLanguage(language is "en" or "es" ? language : "auto")
                .WithProbabilities()
                .WithProgressHandler(p => progress?.Report(p));
            await using var processor = builder.Build();

            var tokens = new List<(string Text, float Probability)>();
            var texts = new List<string>();
            var detected = language;
            await foreach (var segment in processor.ProcessAsync(samples, ct))
            {
                texts.Add(segment.Text.Trim());
                detected = segment.Language ?? detected;
                tokens.AddRange((segment.Tokens ?? []).Select(t => (t.Text ?? "", t.Probability)));
            }

            progress?.Report(100);
            var text = string.Join(' ', texts.Where(t => t.Length > 0)).Trim();
            var words = TranscriptWords.FromTokens(tokens, LowConfidence);
            if (words.Count == 0 && text.Length > 0)
            {
                words = [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new TranscriptWord(w, false))];
            }

            return new Transcript(text, words, TimeSpan.FromSeconds(samples.Length / (double)SampleRate), _loadedModel ?? "", detected, timer.Elapsed);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PrepareCoreAsync()
    {
        try
        {
            var selected = await models.SelectedAsync();
            if (_factory is not null && _loadedModel == selected)
            {
                Set(VoiceReadiness.Ready);
                return;
            }

            if (!models.IsInstalled(selected))
            {
                // "base downloads on first voice use": the download runs in the background, progress shows in Settings
                // and in the capture bar.
                Set(VoiceReadiness.Downloading);
                await models.DownloadAsync(selected);
                if (!models.IsInstalled(selected))
                {
                    Error = "The Whisper model could not be downloaded. Check your connection, or download it in Settings → Voice.";
                    Set(VoiceReadiness.Failed);
                    return;
                }
            }

            Set(VoiceReadiness.Preparing);
            var timer = Stopwatch.StartNew();
            var factory = WhisperFactory.FromPath(models.PathOf(selected));
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    // Shut down while the model was loading: do not keep it past Dispose.
                    factory.Dispose();
                    return;
                }

                if (_factory is null)
                {
                    // The loaded model must be freed before the process exits: on macOS, ggml's Metal backend
                    // aborts in its C++ static destructor if the model's GPU buffers are still registered, and macOS
                    // reports a crash. The host disposes this singleton on a normal shutdown; ProcessExit also covers
                    // Environment.Exit (the desktop updater's restart), which skips that. Quitting through the C
                    // exit() (⌘Q) fires neither, which is why the desktop app hooks the macOS quit itself.
                    AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                }

                _factory?.Dispose();
                _factory = factory;
                _loadedModel = selected;
            }
            finally
            {
                _gate.Release();
            }

            logger.LogInformation("Loaded Whisper {Model} in {Seconds:0.00} s", selected, timer.Elapsed.TotalSeconds);
            Error = null;
            Set(VoiceReadiness.Ready);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Preparing voice failed");
            Error = $"Voice could not start: {ex.Message}";
            Set(VoiceReadiness.Failed);
        }
    }

    private void Set(VoiceReadiness readiness)
    {
        Readiness = readiness;
        Changed?.Invoke();
    }

    private void OnProcessExit(object? sender, EventArgs e) => Dispose();

    /// <summary>Frees the loaded model. Safe to call more than once (the host and ProcessExit may both call it).</summary>
    public void Dispose()
    {
        // The gate is not disposed: a load finishing in the background still takes it, sees _disposed and frees
        // its model. A SemaphoreSlim holds no native handle unless AvailableWaitHandle is used, so nothing leaks.
        lock (_prepareLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;

        // Freeing the model under a running transcription would crash in native code, so wait for it to finish.
        // On shutdown the host has already stopped the transcription worker, so this is normally immediate.
        if (!_gate.Wait(_disposeWait))
        {
            logger.LogWarning("A transcription was still running at shutdown; the Whisper model was not freed");
            return;
        }

        try
        {
            _factory?.Dispose();
            _factory = null;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Turns Whisper's sub-word tokens into words with a confidence flag.</summary>
public static class TranscriptWords
{
    /// <summary>
    /// A token starting with a space starts a new word; the others continue it ("PAY", "-", "14", "23"). Special
    /// tokens (<c>[_BEG_]</c>, <c>&lt;|en|&gt;</c>) are skipped. A word is low confidence when any of its tokens is.
    /// </summary>
    public static List<TranscriptWord> FromTokens(IEnumerable<(string Text, float Probability)> tokens, float threshold)
    {
        var words = new List<TranscriptWord>();
        var current = "";
        var low = false;

        foreach (var (text, probability) in tokens)
        {
            if (text.Length == 0 || text.StartsWith("[_", StringComparison.Ordinal) || text.StartsWith("<|", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.StartsWith(' ') && current.Length > 0)
            {
                Flush();
            }

            current += text;
            low |= probability < threshold;
        }

        Flush();
        return words;

        void Flush()
        {
            var word = current.Trim();
            if (word.Length > 0)
            {
                words.Add(new TranscriptWord(word, low));
            }

            current = "";
            low = false;
        }
    }
}

/// <summary>One recording waiting for Whisper.</summary>
public sealed record TranscriptionJob(float[] Samples, IProgress<int>? Progress, TaskCompletionSource<Transcript> Done, CancellationToken Cancel);

/// <summary>Queue in front of <see cref="TranscriptionWorker"/>: Whisper uses every core, so recordings run one at a time.</summary>
public sealed class TranscriptionQueue
{
    private readonly Channel<TranscriptionJob> _channel = Channel.CreateUnbounded<TranscriptionJob>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Queues the samples and waits for the transcript.</summary>
    public async Task<Transcript> TranscribeAsync(float[] samples, IProgress<int>? progress, CancellationToken ct = default)
    {
        var done = new TaskCompletionSource<Transcript>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.Writer.WriteAsync(new TranscriptionJob(samples, progress, done, ct), ct);
        return await done.Task.WaitAsync(ct);
    }

    public IAsyncEnumerable<TranscriptionJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Reads recordings from <see cref="TranscriptionQueue"/> and runs them through the <see cref="ITranscriber"/>.</summary>
public sealed class TranscriptionWorker(TranscriptionQueue queue, ITranscriber transcriber) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.ReadAllAsync(stoppingToken))
        {
            if (job.Cancel.IsCancellationRequested)
            {
                job.Done.TrySetCanceled(job.Cancel);
                continue;
            }

            try
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Cancel);
                job.Done.TrySetResult(await transcriber.TranscribeAsync(job.Samples, job.Progress, both.Token));
            }
            catch (Exception ex)
            {
                job.Done.TrySetException(ex);
            }
        }
    }
}
