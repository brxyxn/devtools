using DevTools.Core.Settings;
using Microsoft.Extensions.Logging;

namespace DevTools.AI.Voice;

/// <summary>Where voice data lives: the downloaded Whisper models.</summary>
/// <param name="ModelsDirectory"><c>&lt;data dir&gt;/whisper</c>, next to the database (never in the install folder).</param>
public sealed record VoiceOptions(string ModelsDirectory);

/// <summary>A Whisper model the user can pick. Sizes are the ggml file sizes.</summary>
public sealed record WhisperModelInfo(string Name, long SizeBytes, string Note)
{
    public string FileName => $"ggml-{Name}.bin";

    /// <summary>Hugging Face hosts the ggml builds of the Whisper models (the same source Whisper.net's downloader uses).</summary>
    public Uri DownloadUrl => new($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{FileName}");
}

/// <summary>State of one model on this machine.</summary>
public enum ModelState
{
    NotInstalled,
    Downloading,
    Installed,
}

/// <summary>
/// One model's state for Settings → Voice. <c>Downloaded</c> / <c>Total</c> are bytes while downloading (Total is the
/// server's Content-Length, else the catalogue size); <c>Error</c> says why the last download failed.
/// </summary>
public sealed record ModelStatus(WhisperModelInfo Model, ModelState State, long Downloaded, long Total, bool InUse, string? Error)
{
    public int Percent => Total <= 0 ? 0 : (int)(Downloaded * 100 / Total);
}

/// <summary>Voice settings keys.</summary>
public static class VoiceSettingKeys
{
    public const string Model = "voice.model";
    public const string Language = "voice.language";
    public const string Microphone = "voice.microphone";
}

/// <summary>
/// Downloads, lists, selects and deletes Whisper models (Settings → Voice). Downloads report progress through
/// <see cref="Changed"/> and can be cancelled; a partial file is never mistaken for a model.
/// </summary>
public sealed class WhisperModelManager(VoiceOptions options, ISettingsStore settings, IHttpClientFactory http, ILogger<WhisperModelManager> logger)
{
    public const string HttpClientName = "whisper";
    public const string DefaultModel = "base";

    public static IReadOnlyList<WhisperModelInfo> Catalogue { get; } =
    [
        new("tiny", 77_691_713, "Fastest, lowest accuracy"),
        new("base", 147_951_465, "Recommended balance"),
        new("small", 487_601_967, "Better accents and jargon"),
        new("medium", 1_533_763_059, "Best accuracy, slow on CPU"),
    ];

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Download> _downloads = [];
    private readonly Dictionary<string, string> _errors = [];

    /// <summary>Raised on download progress, completion, cancellation, deletion and model switches.</summary>
    public event Action? Changed;

    public string PathOf(string model) => Path.Combine(options.ModelsDirectory, Info(model).FileName);

    public bool IsInstalled(string model) => File.Exists(PathOf(model));

    public Task<string> SelectedAsync(CancellationToken ct = default) => settings.GetAsync(VoiceSettingKeys.Model, DefaultModel, ct);

    public async Task<IReadOnlyList<ModelStatus>> GetAllAsync(CancellationToken ct = default)
    {
        var selected = await SelectedAsync(ct);
        lock (_lock)
        {
            return Catalogue.Select(m =>
            {
                _errors.TryGetValue(m.Name, out var error);
                if (_downloads.TryGetValue(m.Name, out var d))
                {
                    return new ModelStatus(m, ModelState.Downloading, d.Downloaded, d.Total, false, null);
                }

                return new ModelStatus(m, IsInstalled(m.Name) ? ModelState.Installed : ModelState.NotInstalled, 0, m.SizeBytes, m.Name == selected && IsInstalled(m.Name), error);
            }).ToList();
        }
    }

    /// <summary>Use an installed model for transcription from now on.</summary>
    public async Task SelectAsync(string model, CancellationToken ct = default)
    {
        Info(model);
        await settings.SetAsync(VoiceSettingKeys.Model, model, ct);
        Changed?.Invoke();
    }

    /// <summary>
    /// Starts downloading in the background (does nothing if already downloading or installed). The returned task
    /// completes when the download finishes, fails or is cancelled; it never throws.
    /// </summary>
    public Task DownloadAsync(string model)
    {
        var info = Info(model);
        lock (_lock)
        {
            if (_downloads.TryGetValue(model, out var running))
            {
                return running.Task;
            }

            if (IsInstalled(model))
            {
                return Task.CompletedTask;
            }

            _errors.Remove(model);
            var download = new Download(info.SizeBytes);
            _downloads[model] = download;
            // DEV NOTE: Task.Run starts the download on the thread pool and returns at once (Go: `go download()`).
            // The caller can await download.Task to know when it ends.
            download.Task = Task.Run(() => RunAsync(info, download));
            return download.Task;
        }
    }

    public void CancelDownload(string model)
    {
        lock (_lock)
        {
            if (_downloads.TryGetValue(model, out var download))
            {
                download.Cancel.Cancel();
            }
        }
    }

    /// <summary>Deletes an installed model. The model in use cannot be deleted (pick another first).</summary>
    public async Task<bool> DeleteAsync(string model, CancellationToken ct = default)
    {
        if (model == await SelectedAsync(ct) || !IsInstalled(model))
        {
            return false;
        }

        File.Delete(PathOf(model));
        Changed?.Invoke();
        return true;
    }

    public static WhisperModelInfo Info(string model) =>
        Catalogue.FirstOrDefault(m => m.Name == model) ?? throw new ArgumentException($"Unknown Whisper model '{model}'.", nameof(model));

    private async Task RunAsync(WhisperModelInfo info, Download download)
    {
        var target = PathOf(info.Name);
        var partial = target + ".part";
        try
        {
            Directory.CreateDirectory(options.ModelsDirectory);
            using var client = http.CreateClient(HttpClientName);
            using var response = await client.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, download.Cancel.Token);
            response.EnsureSuccessStatusCode();
            download.Total = response.Content.Headers.ContentLength ?? info.SizeBytes;

            await using (var source = await response.Content.ReadAsStreamAsync(download.Cancel.Token))
            await using (var file = File.Create(partial))
            {
                var buffer = new byte[1 << 16];
                var lastReport = DateTime.UtcNow;
                int read;
                while ((read = await source.ReadAsync(buffer, download.Cancel.Token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), download.Cancel.Token);
                    download.Downloaded += read;
                    // About five progress events a second is smooth enough and keeps re-renders cheap.
                    if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(200))
                    {
                        lastReport = DateTime.UtcNow;
                        Changed?.Invoke();
                    }
                }
            }

            // Only a complete file gets the real name, so an interrupted download is never loaded as a model.
            File.Move(partial, target, overwrite: true);
            logger.LogInformation("Downloaded Whisper model {Model} ({Bytes} bytes)", info.Name, download.Downloaded);
        }
        catch (OperationCanceledException)
        {
            TryDelete(partial);
        }
        catch (Exception ex)
        {
            TryDelete(partial);
            logger.LogWarning(ex, "Downloading Whisper model {Model} failed", info.Name);
            lock (_lock)
            {
                _errors[info.Name] = $"Download failed: {ex.Message}";
            }
        }
        finally
        {
            lock (_lock)
            {
                _downloads.Remove(info.Name);
            }

            download.Cancel.Dispose();
            Changed?.Invoke();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Still open by a dying stream; the next download overwrites it.
        }
    }

    private sealed class Download(long total)
    {
        public CancellationTokenSource Cancel { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;

        // DEV NOTE: written by the download thread, read by the UI. A torn read of a progress counter is harmless,
        // so no lock; Interlocked would be the strict choice.
        public long Downloaded { get; set; }
        public long Total { get; set; } = total;
    }
}
