using Bunit;
using DevTools.AI;
using DevTools.AI.Voice;
using DevTools.Core.Mermaid;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.Core.Tracker;
using DevTools.Core.Updates;
using DevTools.Tests.Shared;
using DevTools.UI.Editor;
using DevTools.UI.Pages;
using DevTools.UI.Shell;
using DevTools.UI.Tools.Base64;
using DevTools.UI.Tools.DiffViewer;
using DevTools.UI.Tools.JsonMinifier;
using DevTools.UI.Tools.JsonNormalizer;
using DevTools.UI.Tools.JsonValidator;
using DevTools.UI.Tools.JsonViewer;
using DevTools.UI.Tools.Mermaid;
using DevTools.UI.Tools.RegexChecker;
using DevTools.UI.Tools.Tracker;
using DevTools.UI.Tools.Uuid;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace DevTools.UI.Tests;

/// <summary>
/// A tool that exists only in the tests: proves that registering a tool is enough for it to appear in the
/// sidebar, palette, shortcut help and Home grid, without editing shell code (spec acceptance criterion).
/// </summary>
public sealed class SampleTool : IToolModule
{
    public string Id => "sample";
    public string Title => "Sample Tool";
    public string Description => "Only registered in tests";
    public string Group => "Testing";
    public string Icon => "bolt";
    public string Route => "/tools/sample";
    public int Order => 0;
    public IReadOnlyList<ToolAction> Actions { get; } = [new("sample-run", "Run the sample", "play", new KeyChord("Mod+J"))];
    public IReadOnlyList<ShortcutGroup> Shortcuts => [];
}

/// <summary>Settings kept in a dictionary, so tests can inspect what the shell saved.</summary>
public sealed class FakeSettingsStore : ISettingsStore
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

/// <summary>Database facts without a database: counts backups so tests can check the Settings → Data buttons.</summary>
public sealed class FakeDatabaseMaintenance : IDatabaseMaintenance
{
    public DatabaseStatus Status { get; set; } = new(@"C:\data\devtools.db", 4_400_000, null);
    public int Backups { get; private set; }
    public int FolderOpens { get; private set; }

    public Task<DatabaseStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(Status);

    public Task<DatabaseBackup> BackUpAsync(CancellationToken ct = default)
    {
        Backups++;
        var created = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);
        Status = Status with { LastBackupUtc = created };
        // A path native to the OS running the tests: Path.GetFileName only splits on '\' on Windows (CI runs Linux).
        return Task.FromResult(new DatabaseBackup(Path.Combine(Path.GetTempPath(), "devtools.db.bak-0.1.0-20261201T093000Z"), created));
    }

    public void OpenFolder() => FolderOpens++;
}

/// <summary>Secrets in a dictionary (no encryption), so tests can check what Settings stored.</summary>
public sealed class FakeSecretStore : ISecretStore
{
    public Dictionary<string, string> Values { get; } = [];

    public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(Values.GetValueOrDefault(key));

    public Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        Values[key] = value;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        Values.Remove(key);
        return Task.CompletedTask;
    }
}

/// <summary>Per-tool state (tabs, drafts) in a dictionary keyed "tool/key".</summary>
public sealed class FakeToolStateStore : IToolStateStore
{
    public Dictionary<string, object?> Values { get; } = [];

    public Task<T?> GetAsync<T>(string toolId, string key, CancellationToken ct = default) =>
        Task.FromResult(Values.TryGetValue($"{toolId}/{key}", out var v) && v is T t ? t : default);

    /// <summary>Awaited before a value is stored, with its "tool/key": lets a test hold one write, like a slow disk.</summary>
    public Func<string, Task>? BeforeSet { get; set; }

    public async Task<bool> SetAsync<T>(string toolId, string key, T value, CancellationToken ct = default)
    {
        if (BeforeSet is { } hold)
        {
            await hold($"{toolId}/{key}");
        }

        Values[$"{toolId}/{key}"] = value;
        return true;
    }

    public Task DeleteAsync(string toolId, string key, CancellationToken ct = default)
    {
        Values.Remove($"{toolId}/{key}");
        return Task.CompletedTask;
    }
}

/// <summary>An updater whose next check result the test decides; counts what the UI asked of it.</summary>
public sealed class FakeUpdateService : IUpdateService
{
    public UpdateState State { get; private set; } = UpdateState.Initial;
    public event Action? Changed;
    public bool CanRestartToUpdate { get; set; }

    /// <summary>The state a check ends in.</summary>
    public UpdateState NextCheck { get; set; } = new(UpdateStatus.UpToDate, LastCheckedUtc: DateTime.UtcNow);

    public int Checks { get; private set; }
    public int Restarts { get; private set; }
    public int ReleaseNotesOpened { get; private set; }

    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task CheckAsync(CancellationToken ct = default)
    {
        Checks++;
        Set(NextCheck);
        return Task.CompletedTask;
    }

    public void RestartToUpdate() => Restarts++;
    public void DismissBanner() => Set(State with { BannerDismissed = true });
    public void OpenReleaseNotes() => ReleaseNotesOpened++;

    /// <summary>Changes the state as the real updater would, from outside any component.</summary>
    public void Set(UpdateState state)
    {
        State = state;
        Changed?.Invoke();
    }
}

/// <summary>The host environment; tests flip <see cref="EnvironmentName"/> to see Development-only UI.</summary>
public sealed class FakeHostEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Production;
    public string ApplicationName { get; set; } = "DevTools.Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>Base class for shell tests: shell services, the sample tool, and a faked shell.js.</summary>
// DEV NOTE: inheriting BunitContext gives each test a fresh in-memory renderer + DI container; xUnit creates a
// new instance of the test class per test, so nothing leaks between tests (like t.Run isolation in Go).
public abstract class ShellTestContext : BunitContext
{
    protected FakeSettingsStore Settings { get; } = new();
    protected FakeDatabaseMaintenance Data { get; } = new();
    protected FakeHostEnvironment Environment { get; } = new();
    protected FakeSecretStore Secrets { get; } = new();
    protected FakeUpdateService Updates { get; } = new();
    protected InMemoryTrackerStore TrackerStore { get; } = new();
    protected FakeToolStateStore ToolState { get; } = new();

    /// <summary>Wednesday 2 Dec 2026, 09:00 UTC.</summary>
    protected FakeClock Clock { get; } = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    /// <summary>The model the tracker talks to; tests replace its script.</summary>
    protected ScriptedChatClientFactory Model { get; set; } = new(ScriptedChatClient.Say("Done."));

    /// <summary>The fake of wwwroot/js/shell.js; tests check which functions the shell called.</summary>
    protected BunitJSModuleInterop ShellJs { get; }

    /// <summary>The fake of dist/codeEditor.js (Monaco); every editor gets id 7.</summary>
    protected BunitJSModuleInterop EditorJs { get; }

    /// <summary>The fake of wwwroot/js/tracker.js (microphone, focus, clipboard).</summary>
    protected BunitJSModuleInterop TrackerJs { get; }

    /// <summary>The fake of wwwroot/js/jsonValidator.js (files, drag-and-drop, clipboard).</summary>
    protected BunitJSModuleInterop ValidatorJs { get; }

    /// <summary>The fake of wwwroot/js/jsonViewer.js (files, drag-and-drop, clipboard, tree scrolling).</summary>
    protected BunitJSModuleInterop ViewerJs { get; }

    /// <summary>The fake of wwwroot/js/jsonMinifier.js (files, drag-and-drop, clipboard, download).</summary>
    protected BunitJSModuleInterop MinifierJs { get; }

    /// <summary>The fake of wwwroot/js/jsonNormalizer.js (files, drag-and-drop, clipboard, download).</summary>
    protected BunitJSModuleInterop NormalizerJs { get; }

    /// <summary>The fake of wwwroot/js/base64.js (files, drag-and-drop, clipboard, preview blob, download).</summary>
    protected BunitJSModuleInterop Base64Js { get; }

    /// <summary>The fake of wwwroot/js/uuid.js (drag-and-drop, clipboard, download).</summary>
    protected BunitJSModuleInterop UuidJs { get; }

    /// <summary>The fake of wwwroot/js/regex.js (files, drag-and-drop, clipboard, focus).</summary>
    protected BunitJSModuleInterop RegexJs { get; }

    /// <summary>The fake of wwwroot/js/diffViewer.js (files per side, drag-and-drop, clipboard).</summary>
    protected BunitJSModuleInterop DiffJs { get; }

    /// <summary>The fake of dist/mermaid-interop.js (render, pan/zoom, export, files). <c>render</c> answers a
    /// 400 × 300 diagram unless a test sets up another answer.</summary>
    protected BunitJSModuleInterop MermaidJs { get; }

    /// <summary>Saved diagrams, in memory.</summary>
    protected InMemoryDiagramRepository Diagrams { get; }

    /// <summary>What every provider's model list answers; set <see cref="FakeModelServer.Json"/> per test.</summary>
    protected FakeModelServer Models { get; } = new();

    // DEV NOTE: a static constructor runs once, before the first instance (Go: a package-level init()). bUnit's
    // WaitFor* helpers give up after 1 s by default; the CI runners are slower and busier than a laptop, and tests
    // there failed only because a restore or re-render took longer (CI run 48436158098). A passing wait returns as
    // soon as its condition holds, so a longer limit only slows down a test that is failing anyway.
    static ShellTestContext() => DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    protected ShellTestContext()
    {
        Services.AddDevToolsShell();
        Services.AddTool<SampleTool>();
        Services.AddSingleton<SampleTool>(); // so SampleToolPage can inject it
        Services.AddSingleton<ISettingsStore>(Settings);
        Services.AddSingleton<IDatabaseMaintenance>(Data);
        Services.AddSingleton<IHostEnvironment>(Environment);
        Services.AddSingleton<ISecretStore>(Secrets);
        Services.AddSingleton<IUpdateService>(Updates);
        Services.AddSingleton(_ => new AppInfo("0.1.0", Channel, "Windows x64", @"C:\data\devtools.db"));
        // The Daily Tracker, as the host registers it, on an in-memory store and a fixed clock. Its Settings
        // sections (AI providers, Voice, Ticket links) are part of the drawer, so every shell test needs it.
        Services.AddSingleton<IToolStateStore>(ToolState);
        Services.AddSingleton<ITrackerStore>(TrackerStore);
        Services.AddSingleton<TimeProvider>(Clock);
        Services.AddSingleton<IChatClientFactory>(Model);
        // Settings → AI providers lists models over HTTP: tests answer from Models instead of the real APIs.
        Services.AddSingleton(new ModelCatalog(Models));
        Services.AddTrackerTool(new VoiceOptions(Path.Combine(Path.GetTempPath(), "devtools-ui-tests-whisper")));
        Services.AddJsonValidatorTool();
        Services.AddJsonViewerTool();
        Services.AddJsonMinifierTool();
        Services.AddJsonNormalizerTool();
        Services.AddBase64Tool();
        Services.AddUuidTool();
        Services.AddRegexCheckerTool();
        Services.AddDiffViewerTool();
        Diagrams = new InMemoryDiagramRepository(Clock);
        Services.AddSingleton<IDiagramRepository>(Diagrams);
        Services.AddMermaidTool();

        // DEV NOTE: bUnit has no browser, so JS calls are faked. Loose mode answers any call we did not set up
        // with a default value (Blazor's built-in calls such as FocusAsync included); the setups below give the
        // shell module realistic answers.
        JSInterop.Mode = JSRuntimeMode.Loose;
        ShellJs = JSInterop.SetupModule("./_content/devtools-ui/js/shell.js");
        ShellJs.Mode = JSRuntimeMode.Loose;
        ShellJs.Setup<string>("init", _ => true).SetResult("dark");
        ShellJs.Setup<string>("setTheme", i => (string?)i.Arguments[0] == "light").SetResult("light");
        ShellJs.Setup<string>("setTheme", i => (string?)i.Arguments[0] != "light").SetResult("dark");
        ShellJs.Setup<bool>("isNarrow").SetResult(false);
        EditorJs = JSInterop.SetupModule("./_content/devtools-ui/dist/codeEditor.js");
        EditorJs.Mode = JSRuntimeMode.Loose;
        EditorJs.Setup<int>("create", _ => true).SetResult(7);
        TrackerJs = JSInterop.SetupModule("./_content/devtools-ui/js/tracker.js");
        TrackerJs.Mode = JSRuntimeMode.Loose;
        ValidatorJs = JSInterop.SetupModule("./_content/devtools-ui/js/jsonValidator.js");
        ValidatorJs.Mode = JSRuntimeMode.Loose;
        ViewerJs = JSInterop.SetupModule("./_content/devtools-ui/js/jsonViewer.js");
        ViewerJs.Mode = JSRuntimeMode.Loose;
        MinifierJs = JSInterop.SetupModule("./_content/devtools-ui/js/jsonMinifier.js");
        MinifierJs.Mode = JSRuntimeMode.Loose;
        NormalizerJs = JSInterop.SetupModule("./_content/devtools-ui/js/jsonNormalizer.js");
        NormalizerJs.Mode = JSRuntimeMode.Loose;
        Base64Js = JSInterop.SetupModule("./_content/devtools-ui/js/base64.js");
        Base64Js.Mode = JSRuntimeMode.Loose;
        Base64Js.Setup<bool>("init", _ => true).SetResult(true); // the browser can show PDFs inline
        UuidJs = JSInterop.SetupModule("./_content/devtools-ui/js/uuid.js");
        UuidJs.Mode = JSRuntimeMode.Loose;
        RegexJs = JSInterop.SetupModule("./_content/devtools-ui/js/regex.js");
        RegexJs.Mode = JSRuntimeMode.Loose;
        DiffJs = JSInterop.SetupModule("./_content/devtools-ui/js/diffViewer.js");
        DiffJs.Mode = JSRuntimeMode.Loose;
        MermaidJs = JSInterop.SetupModule("./_content/devtools-ui/dist/mermaid-interop.js");
        MermaidJs.Mode = JSRuntimeMode.Loose;
        MermaidJs.Setup<RenderResult>("render", _ => true).SetResult(new RenderResult(true, 12, 400, 300, null));
        MermaidJs.Setup<DiagramSize>("size").SetResult(new DiagramSize(400, 300));
        EditorJs.Setup<DiffEditorIds>("createDiff", _ => true).SetResult(new DiffEditorIds(1, 2, 3));
    }

    /// <summary>The channel AppInfo reports; set it before the first render.</summary>
    protected AppChannel Channel { get; set; } = AppChannel.Web;

    protected ShellState Shell => Services.GetRequiredService<ShellState>();

    /// <summary>Renders the full layout with <typeparamref name="TPage"/> as the page.</summary>
    protected IRenderedComponent<MainLayout> RenderShell<TPage>() where TPage : IComponent =>
        Render<MainLayout>(p => p.Add(l => l.Body, b =>
        {
            b.OpenComponent<TPage>(0);
            b.CloseComponent();
        }));

    protected IRenderedComponent<MainLayout> RenderHome() => RenderShell<Home>();

    /// <summary>
    /// Waits until a page's debounced save has written <paramref name="key"/> and <paramref name="saved"/> holds, then
    /// returns the value. Replaces "sleep 700 ms, then assert", which failed on slow CI runners.
    /// </summary>
    // DEV NOTE: the pages save from their own async code, which runs on the renderer's dispatcher, so the dictionary
    // is read there too (Dispatcher.InvokeAsync ≈ posting to the one goroutine that owns the map).
    protected async Task<T> WaitForToolStateAsync<T>(string key, Func<T, bool>? saved = null)
    {
        var deadline = DateTime.UtcNow + DefaultWaitTimeout;
        while (true)
        {
            var value = await Renderer.Dispatcher.InvokeAsync(() => ToolState.Values.TryGetValue(key, out var v) ? v : null);
            if (value is T typed && (saved is null || saved(typed)))
            {
                return typed;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tool state '{key}' was not saved as expected within {DefaultWaitTimeout.TotalSeconds} s (now: {value ?? "missing"}).");
            }

            await Task.Delay(25, Xunit.TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>Answers every model-list request with <see cref="Json"/> and counts the requests.</summary>
public sealed class FakeModelServer : HttpMessageHandler, IHttpClientFactory
{
    public string Json { get; set; } = """{"data":[]}""";

    public List<Uri> Requests { get; } = [];

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Json) });
    }
}
