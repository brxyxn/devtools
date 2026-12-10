using System.Net;
using DevTools.AI.Voice;
using DevTools.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevTools.AI.Tests;

/// <summary>Model downloads (progress, cancel, failure), switching and deleting, against a fake HTTP server.</summary>
public sealed class WhisperModelManagerTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "devtools-whisper-tests-" + Guid.NewGuid().ToString("N"));
    private readonly MemorySettingsStore _settings = new();
    private readonly SlowServer _server = new();

    private WhisperModelManager Manager() =>
        new(new VoiceOptions(_dir), _settings, new SingleClientFactory(new HttpClient(_server)), NullLogger<WhisperModelManager>.Instance);

    [Fact]
    public async Task A_download_reports_progress_and_installs_the_complete_file()
    {
        var models = Manager();
        var download = models.DownloadAsync("tiny");

        await _server.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        _server.Send(1000); // first half
        await WaitUntilAsync(async () => (await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny") is { State: ModelState.Downloading, Downloaded: 1000 });
        var status = (await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny");
        Assert.Equal(2000, status.Total); // the server's Content-Length
        Assert.Equal(50, status.Percent);
        Assert.False(models.IsInstalled("tiny"));

        _server.Send(1000);
        _server.Finish();
        await download.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.True(models.IsInstalled("tiny"));
        Assert.Equal(2000, new FileInfo(models.PathOf("tiny")).Length);
        Assert.False(File.Exists(models.PathOf("tiny") + ".part"));
    }

    [Fact]
    public async Task Cancelling_leaves_nothing_behind()
    {
        var models = Manager();
        var download = models.DownloadAsync("tiny");
        await _server.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        _server.Send(500);
        await WaitUntilAsync(async () => (await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny").Downloaded == 500);

        models.CancelDownload("tiny");
        await download.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var status = (await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny");
        Assert.Equal(ModelState.NotInstalled, status.State);
        Assert.Null(status.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task A_failed_download_says_why()
    {
        _server.Status = HttpStatusCode.NotFound;
        var models = Manager();

        await models.DownloadAsync("tiny").WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var status = (await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny");
        Assert.Equal(ModelState.NotInstalled, status.State);
        Assert.StartsWith("Download failed", status.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Models_can_be_switched_and_only_unused_ones_deleted()
    {
        var models = Manager();
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(models.PathOf("tiny"), [1, 2, 3], Ct);
        await File.WriteAllBytesAsync(models.PathOf("base"), [1, 2, 3], Ct);

        // base is the default selection.
        Assert.True((await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "base").InUse);
        Assert.False(await models.DeleteAsync("base", Ct));

        await models.SelectAsync("tiny", Ct);

        Assert.True((await models.GetAllAsync(Ct)).Single(m => m.Model.Name == "tiny").InUse);
        Assert.True(await models.DeleteAsync("base", Ct));
        Assert.False(models.IsInstalled("base"));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(25, Ct);
        }

        Assert.Fail("Condition not reached in 5 s.");
    }

    public void Dispose()
    {
        _server.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        // The manager disposes each client it gets; this one must survive that, so hand out a wrapper per call.
        public HttpClient CreateClient(string name) => new(new PassThrough(client), disposeHandler: true);

        private sealed class PassThrough(HttpClient inner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                inner.SendAsync(new HttpRequestMessage(request.Method, request.RequestUri), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
    }

    /// <summary>A server whose body arrives only when the test sends it, so progress and cancel can be observed.</summary>
    // DEV NOTE: System.IO.Pipelines.Pipe is an in-memory byte pipe (Go: io.Pipe): the test writes, the response reads.
    private sealed class SlowServer : HttpMessageHandler
    {
        private readonly System.IO.Pipelines.Pipe _pipe = new();

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Send(int bytes)
        {
            _pipe.Writer.WriteAsync(new byte[bytes]).AsTask().GetAwaiter().GetResult();
        }

        public void Finish() => _pipe.Writer.Complete();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            if (Status != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(Status));
            }

            var content = new StreamContent(_pipe.Reader.AsStream());
            content.Headers.ContentLength = 2000;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
