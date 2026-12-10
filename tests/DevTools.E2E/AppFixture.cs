using System.Net;
using System.Text;
using DevTools.AI;
using DevTools.AI.Voice;
using DevTools.Core.Storage;
using DevTools.Core.Tracker;
using DevTools.Data;
using DevTools.Tests.Shared;
using DevTools.UI.Tools.Tracker;
using DevTools.Web.Updates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace DevTools.E2E;

/// <summary>
/// The whole app on a real localhost port with a throwaway data folder, a scripted AI model and a fake GitHub
/// release feed; plus one browser. Shared by every test in the collection, like a TestMain in Go.
/// </summary>
// DEV NOTE: WebApplicationFactory<Program> boots the real Program (DevToolsHost.Build) in-process. UseKestrel()
// (new in .NET 10) makes it listen on a real socket instead of the in-memory TestServer, which a browser needs.
public sealed class AppFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "devtools-e2e-" + Guid.NewGuid().ToString("N"));
    private IPlaywright? _playwright;

    public AppFixture()
    {
        // Read by DevToolsHost while it builds, so it must be set before the server starts. Never the real database.
        Environment.SetEnvironmentVariable(DataPaths.DataDirVariable, _dataDir);
        UseKestrel(0);
    }

    /// <summary>The AI model; each test sets its script before capturing.</summary>
    public ScriptedChatClientFactory Model { get; } = new(ScriptedChatClient.Say("Done."));

    /// <summary>The voice engine: always ready, never downloads Whisper.</summary>
    public FakeVoice Voice { get; } = new();

    /// <summary>The app's own log messages (DevTools.*, Debug and up), for failure messages.</summary>
    public ServerLog ServerLog { get; } = new();

    public IBrowser Browser { get; private set; } = default!;

    public string BaseUrl => ClientOptions.BaseAddress.ToString().TrimEnd('/');

    // DEV NOTE: ConfigureTestServices runs after the app's own registrations, and for a single service the last
    // registration wins: these replace the real ones, like passing fakes to a Go constructor in a test.
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(ServerLog);
                // A rule for this provider only: the console keeps its Information minimum, the in-memory log also
                // gets the app's Debug lines (CaptureBar's recording steps).
                logging.AddFilter<ServerLog>("DevTools", LogLevel.Debug);
                logging.AddFilter<ServerLog>("Microsoft", LogLevel.None);
                logging.AddFilter<ServerLog>("System", LogLevel.None);
            })
            .ConfigureTestServices(services =>
        {
            services.AddSingleton<IChatClientFactory>(Model);
            // Voice: no 148 MB Whisper download from huggingface.co and no native library on the runner. The UI asks
            // IVoice, the transcription worker ITranscriber; both are the fake.
            services.AddSingleton<IVoice>(Voice);
            services.AddSingleton<ITranscriber>(Voice);
            // "Check for updates" talks to this instead of api.github.com.
            services.AddHttpClient(GitHubReleaseUpdateService.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new FakeReleaseFeed("v9.9.9"));
            // Settings → AI providers lists models: answered here instead of api.anthropic.com.
            services.AddHttpClient(ModelCatalog.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new FakeModelList());
        });

    public async ValueTask InitializeAsync()
    {
        StartServer();

        // A provider "key" so the tracker uses the (scripted) model. Stored through the app's own encrypted store.
        var ai = Services.GetRequiredService<AiSettings>();
        await ai.SetModelAsync(AiProvider.Claude, "claude-test");
        await ai.SetKeyAsync(AiProvider.Claude, "e2e-test-key");

        _playwright = await Playwright.CreateAsync();
        var channel = Environment.GetEnvironmentVariable("DEVTOOLS_E2E_CHANNEL");
        Browser = await _playwright.Chromium.LaunchAsync(new() { Channel = string.IsNullOrEmpty(channel) ? null : channel });

        // Expect(...) polls until it passes, so a longer limit costs nothing when the app is fast. Playwright's default
        // is 5 s, a third of the 15 s pages get for actions (NewPageAsync). On the shared CI runner, with every test
        // project running at once, a capture's three cards took longer than 5 s: the v1.8.0 release failed on it.
        Assertions.SetDefaultExpectTimeout(15_000);
    }

    /// <summary>
    /// Removes everything <paramref name="toolId"/> has saved, so the test opens the tool as on a first run. Call it
    /// before opening the page, in every test of a tool that restores its last session.
    /// </summary>
    // DEV NOTE: the tests share one database (like a Go TestMain that opens it once), so each one deletes the rows it
    // depends on first: the "truncate in beforeEach" of a Jest suite. Clicking Clear in the page was not enough; Load
    // sample had also saved a schema, and the next test typed its own schema in front of it (v1.15.1 CI run).
    public async Task ResetToolStateAsync(string toolId)
    {
        var dbFactory = Services.GetRequiredService<IDbContextFactory<DevToolsDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.ToolStates.Where(s => s.ToolId == toolId).ExecuteDeleteAsync();
    }

    /// <summary>
    /// Waits until a save that writes several keys in a row has written its last one: <paramref name="lastKey"/>
    /// stored at or after <paramref name="firstKey"/>. Call it after <see cref="WaitForToolStateAsync"/> has seen the
    /// first key's final value, at the end of a test whose last step starts a save.
    /// </summary>
    // DEV NOTE: every test shares one database, and a page keeps writing after its test returns. On a slow runner
    // (single rows took up to 1.4 s in the v1.15.1 release run) the JSON Validator's four writes outlived their test
    // and its schemaEnabled = false landed in the next test, which then reloaded with its schema off. The page runs one
    // save at a time, so once the last key is newer than the first, every earlier save has finished too.
    public async Task WaitForToolStateSaveToFinishAsync(string toolId, string firstKey, string lastKey)
    {
        var dbFactory = Services.GetRequiredService<IDbContextFactory<DevToolsDbContext>>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                var written = await db.ToolStates.AsNoTracking()
                    .Where(s => s.ToolId == toolId && (s.Key == firstKey || s.Key == lastKey))
                    .ToDictionaryAsync(s => s.Key, s => s.UpdatedUtc);
                if (written.TryGetValue(firstKey, out var first) && written.TryGetValue(lastKey, out var last) && last >= first)
                {
                    return;
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tool state {toolId}/{lastKey} was not written after {firstKey} within 30 s.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>
    /// Waits until the tool state <paramref name="key"/> stored for <paramref name="toolId"/> satisfies
    /// <paramref name="saved"/>. Use it before reloading a page to check "Restored from last session".
    /// </summary>
    // DEV NOTE: pages save 500 ms after the last change, then write to SQLite. A fixed sleep before the reload loses
    // that race on a busy CI runner (the v1.3.0 release failed twice this way); polling the store cannot.
    public async Task WaitForToolStateAsync<T>(string toolId, string key, Func<T, bool> saved)
    {
        var store = Services.GetRequiredService<IToolStateStore>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (await store.GetAsync<T>(toolId, key) is { } value && saved(value))
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tool state {toolId}/{key} was not saved within 30 s.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>
    /// Ends a test that left text in the tracker composer: waits until <paramref name="draft"/> is saved as the draft,
    /// closes the page so nothing saves after it, then deletes the draft. Otherwise the next tracker page opens with it.
    /// </summary>
    // DEV NOTE: the order of tests in a collection comes from their unique IDs, which xUnit v3 derives in part from the
    // assembly's path. Another checkout folder (a worktree, the CI runner) gives another order, so a leak that is
    // harmless on CI can fail a test locally. Like t.Cleanup in Go, the test that makes the state removes it.
    public async Task CloseAndClearTrackerDraftAsync(IPage page, string draft)
    {
        await WaitForToolStateAsync<string>(TrackerPage.ToolId, "draft", saved => saved == draft);
        await page.Context.CloseAsync();
        await Services.GetRequiredService<IToolStateStore>().DeleteAsync(TrackerPage.ToolId, "draft");
    }

    /// <summary>
    /// Waits until no capture of today is still running or waiting for answers. Tracker tests call it last, so a
    /// capture they started cannot finish, or ask the shared <see cref="Model"/> again, during the next test.
    /// </summary>
    // DEV NOTE: the tests in a collection run one after another but share this app, its database and Model.Script; a
    // capture is a background job (Channel<T> + hosted worker, like a goroutine reading a chan), so a test that returns
    // while one is in flight leaks it into the next test. This is the "wait for the goroutines" step of a Go test.
    public async Task WaitForCapturesIdleAsync()
    {
        var store = Services.GetRequiredService<ITrackerStore>();
        var today = Services.GetRequiredService<TrackerService>().Today;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var busy = (await store.CapturesAsync(today)).Where(c => c.State is CaptureState.Running or CaptureState.Waiting).ToList();
            if (busy.Count == 0)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Captures still busy after 30 s: {string.Join(", ", busy.Select(c => $"\"{c.Text}\" {c.State}"))}.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>A new tab in a fresh browser context (no shared storage between tests).</summary>
    public async Task<IPage> NewPageAsync()
    {
        var context = await Browser.NewContextAsync(new() { BaseURL = BaseUrl, ViewportSize = new() { Width = 1400, Height = 900 } });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15_000);
        // Browser errors and failed requests go to the test output: what you need when a step times out.
        page.Console += (_, message) =>
        {
            if (message.Type is "error" or "warning")
            {
                Log($"[browser {message.Type}] {message.Text}");
            }
        };
        page.RequestFailed += (_, request) => Log($"[request failed] {request.Url} {request.Failure}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                Log($"[http {response.Status}] {response.Url}");
            }
        };
        return page;
    }

    /// <summary>Opens <paramref name="path"/> and waits until the Blazor circuit (and, on the tracker, its keys) are live.</summary>
    // DEV NOTE: the server prerenders HTML first, then the browser connects over SignalR and attaches handlers. Typing
    // before that is lost, so tests wait for markers that the JS modules set in their init functions.
    public static async Task OpenAsync(IPage page, string path, bool tracker = false)
    {
        await page.GotoAsync(path);
        await page.Locator("html[data-interactive]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        if (tracker)
        {
            await page.Locator("html[data-tracker-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        }
    }

    private static void Log(string line)
    {
        TestContext.Current?.SendDiagnosticMessage(line);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();
        await base.DisposeAsync();
        Environment.SetEnvironmentVariable(DataPaths.DataDirVariable, null);
        // DEV NOTE: Microsoft.Data.Sqlite pools connections, which keeps the file open after the app stops.
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dataDir, recursive: true);
        }
        catch (IOException)
        {
            // Still locked for a moment; it is only a temp folder.
        }
    }

    private sealed class FakeModelList : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"claude-test"}]}""") });
    }

    private sealed class FakeReleaseFeed(string tag) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{ "tag_name": "{{tag}}", "name": "DevTools {{tag}}" }""", Encoding.UTF8, "application/json"),
            });
    }
}

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AppFixture>
{
    public const string Name = "App";
}
