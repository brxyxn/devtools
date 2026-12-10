using System.Net;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.Core.Updates;
using DevTools.Web.Updates;

namespace DevTools.Web.Tests;

/// <summary>The web/Docker update check, with GitHub's API replaced by a canned response.</summary>
public class GitHubReleaseUpdateServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MemorySecrets _secrets = new();

    [Fact]
    public async Task A_newer_release_is_available()
    {
        var (updates, github) = Create(HttpStatusCode.OK, """{ "tag_name": "v0.1.1", "name": "DevTools 0.1.1" }""");

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Available, updates.State.Status);
        Assert.Equal("0.1.1", updates.State.NewVersion);
        var request = Assert.Single(github.Requests);
        Assert.Equal("https://api.github.com/repos/brxyxn/devtools/releases/latest", request.RequestUri!.ToString());
        Assert.Contains("DevTools/0.1.0", request.Headers.UserAgent.ToString()); // GitHub rejects requests without one
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task The_same_release_is_up_to_date()
    {
        var (updates, _) = Create(HttpStatusCode.OK, """{ "tag_name": "v0.1.0" }""");

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.UpToDate, updates.State.Status);
    }

    [Fact]
    public async Task No_release_yet_is_explained()
    {
        var (updates, _) = Create(HttpStatusCode.NotFound, """{ "message": "Not Found" }""");

        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateStatus.Failed, updates.State.Status);
        Assert.Equal("No release found on GitHub.", updates.State.Message);
    }

    [Fact]
    public async Task Rate_limit_is_explained()
    {
        var (updates, _) = Create(HttpStatusCode.Forbidden, """{ "message": "API rate limit exceeded" }""");

        await updates.CheckAsync(Ct);

        Assert.Contains("rate limit", updates.State.Message);
    }

    private (GitHubReleaseUpdateService Updates, FakeGitHub GitHub) Create(HttpStatusCode status, string json)
    {
        var github = new FakeGitHub(status, json);
        var app = new AppInfo("0.1.0", AppChannel.Docker, "Linux x64", "/data/devtools.db");
        return (new GitHubReleaseUpdateService(new FakeHttpClientFactory(github), app, new MemorySettings(), _secrets, TimeProvider.System), github);
    }

    // DEV NOTE: HttpClient sends through an HttpMessageHandler; replacing the handler fakes the network without a
    // server (Go: a custom http.RoundTripper on the client).
    private sealed class FakeGitHub(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class MemorySettings : ISettingsStore
    {
        private readonly Dictionary<string, object?> _values = [];

        public Task<T> GetAsync<T>(string key, T fallback, CancellationToken ct = default) =>
            Task.FromResult(_values.TryGetValue(key, out var v) && v is T t ? t : fallback);

        public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
        {
            _values[key] = value;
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
