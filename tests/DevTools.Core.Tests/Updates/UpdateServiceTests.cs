using DevTools.Core.Settings;
using DevTools.Core.Updates;

namespace DevTools.Core.Tests.Updates;

/// <summary>The shared update flow, with the channel-specific part (GitHub, Velopack) faked.</summary>
public class UpdateServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTime _now = new(2026, 12, 2, 8, 12, 0, DateTimeKind.Utc);

    private readonly MemorySettings _settings = new();
    private readonly MemorySecrets _secrets = new();

    [Fact]
    public async Task Up_to_date_saves_the_check_time()
    {
        var updates = Create(newer: null);

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.UpToDate, updates.State.Status);
        Assert.Equal(_now, updates.State.LastCheckedUtc);
        Assert.Equal(_now, _settings.Values[SettingKeys.UpdatesLastCheckedUtc]);
        Assert.False(updates.State.ShowBanner);
    }

    [Fact]
    public async Task Web_and_docker_report_a_newer_release_without_downloading()
    {
        var updates = Create(newer: "0.1.1");

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Available, updates.State.Status);
        Assert.Equal("0.1.1", updates.State.NewVersion);
        Assert.Equal("https://github.com/brxyxn/devtools/releases/tag/v0.1.1", updates.State.ReleaseUrl);
        Assert.Equal(0, updates.Downloads);
        Assert.True(updates.State.ShowBanner);
    }

    [Fact]
    public async Task Desktop_downloads_with_progress_then_is_ready()
    {
        var updates = Create(newer: "0.1.1", downloads: true);
        var seen = new List<UpdateStatus>();
        updates.Changed += () => seen.Add(updates.State.Status);

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Ready, updates.State.Status);
        Assert.Equal(100, updates.State.Progress);
        Assert.Equal(1, updates.Downloads);
        Assert.Equal([UpdateStatus.Checking, UpdateStatus.Downloading, UpdateStatus.Ready], seen.Distinct());
    }

    [Fact]
    public async Task A_failed_check_becomes_a_message_not_an_exception()
    {
        var updates = Create(error: new HttpRequestException("No such host is known."));

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Failed, updates.State.Status);
        Assert.Equal("No such host is known.", updates.State.Message);
        Assert.False(_settings.Values.ContainsKey(SettingKeys.UpdatesLastCheckedUtc));
    }

    [Fact]
    public async Task Unsupported_copies_say_why()
    {
        var updates = Create(error: new UpdatesUnsupportedException("Updates work in the installed app."));

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Unsupported, updates.State.Status);
        Assert.Equal("Updates work in the installed app.", updates.State.Message);
    }

    [Fact]
    public async Task Load_deletes_the_GitHub_token_saved_while_the_repository_was_private()
    {
        await _secrets.SetAsync(SecretKeys.LegacyGitHubToken, "github_pat_x", Ct);
        var updates = Create(newer: null);

        await updates.LoadAsync(Ct);

        Assert.Null(await _secrets.GetAsync(SecretKeys.LegacyGitHubToken, Ct));
    }

    [Fact]
    public async Task Later_hides_the_banner_but_keeps_the_release()
    {
        var updates = Create(newer: "0.1.1");
        await updates.CheckAsync(Ct);

        updates.DismissBanner();

        Assert.False(updates.State.ShowBanner);
        Assert.Equal(UpdateStatus.Available, updates.State.Status);
    }

    [Fact]
    public async Task Load_restores_the_last_check_time_from_an_earlier_run()
    {
        _settings.Values[SettingKeys.UpdatesLastCheckedUtc] = (DateTime?)_now.AddDays(-1);
        var updates = Create(newer: null);

        await updates.LoadAsync(Ct);

        Assert.Equal(UpdateStatus.Idle, updates.State.Status);
        Assert.Equal(_now.AddDays(-1), updates.State.LastCheckedUtc);
    }

    [Fact]
    public async Task A_second_check_while_one_runs_does_nothing()
    {
        var gate = new TaskCompletionSource();
        var updates = Create(newer: null, waitFor: gate.Task);

        var first = updates.CheckAsync(Ct);
        await updates.CheckAsync(Ct); // returns at once
        gate.SetResult();
        await first;

        Assert.Equal(1, updates.Checks);
    }

    private FakeUpdates Create(string? newer = null, bool downloads = false, Exception? error = null, Task? waitFor = null) =>
        new(_settings, _secrets, new FixedClock(_now)) { Newer = newer, Downloading = downloads, Error = error, WaitFor = waitFor };

    private sealed class FakeUpdates(ISettingsStore settings, ISecretStore secrets, TimeProvider clock) : UpdateService(settings, secrets, clock)
    {
        public string? Newer { get; init; }
        public bool Downloading { get; init; }
        public Exception? Error { get; init; }
        public Task? WaitFor { get; init; }
        public int Checks { get; private set; }
        public int Downloads { get; private set; }

        public override bool CanRestartToUpdate => Downloading;
        protected override bool DownloadsUpdates => Downloading;

        protected override async Task<string?> FindNewerAsync(CancellationToken ct)
        {
            Checks++;
            if (WaitFor is not null)
            {
                await WaitFor;
            }

            return Error is null ? Newer : throw Error;
        }

        protected override Task DownloadAsync(Action<int> progress, CancellationToken ct)
        {
            Downloads++;
            progress(40);
            progress(100);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc);
    }

    private sealed class MemorySettings : ISettingsStore
    {
        public Dictionary<string, object?> Values { get; } = [];

        public Task<T> GetAsync<T>(string key, T fallback, CancellationToken ct = default) =>
            Task.FromResult(Values.TryGetValue(key, out var v) && v is T t ? t : fallback);

        public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class MemorySecrets : ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];

        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(_values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string key, CancellationToken ct = default)
        {
            _values.Remove(key);
            return Task.CompletedTask;
        }
    }
}
