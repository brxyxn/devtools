using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DevTools.AI.Voice;
using DevTools.Core.Shell;
using DevTools.Core.Updates;
using DevTools.Data;
using DevTools.UI;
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
using DevTools.Web.Api;
using DevTools.Web.Security;
using DevTools.Web.Updates;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.Web;

/// <summary>
/// Builds the one ASP.NET Core app that both launchers run: <c>DevTools.Web</c> (browser / Docker) and
/// <c>DevTools.Desktop</c> (Photino window). Launchers only decide where it listens and where its files are.
/// </summary>
public static class DevToolsHost
{
    // DEV NOTE: `Action<WebApplicationBuilder>? configure` is an optional callback, like passing a
    // `func(b *Builder)` option in Go. The Desktop launcher uses it to choose the port; Web passes nothing.
    public static WebApplication Build(WebApplicationOptions options, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(options);

        // ---- Services (the DI container) -----------------------------------------------------------
        // DEV NOTE: everything registered here can be requested by type later (constructor parameters,
        // [Inject] in components, minimal-API handler parameters). Go has no built-in equivalent; it is
        // the wiring you would otherwise write by hand in main().
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();
        builder.Services.AddHealthChecks();
        builder.Services.AddOpenApi();
        // REST JSON writes enums as text ("doing", not 1), matching what the database stores.
        builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        builder.Services.AddDevToolsShell();
        // SQLite in the per-OS data folder; backs up and migrates at startup (DatabaseInitializer).
        var dataDirectory = DataPaths.ResolveDataDirectory();
        builder.Services.AddDevToolsData(new DataOptions(dataDirectory, ProductVersion()));

        // Tools register here, one line each. The tracker's line also adds its services (AI, captures, voice).
        builder.Services.AddTrackerTool(new VoiceOptions(Path.Combine(dataDirectory, "whisper")));
        builder.Services.AddJsonValidatorTool();
        builder.Services.AddJsonViewerTool();
        builder.Services.AddJsonMinifierTool();
        builder.Services.AddJsonNormalizerTool();
        builder.Services.AddBase64Tool();
        builder.Services.AddUuidTool();
        builder.Services.AddRegexCheckerTool();
        builder.Services.AddDiffViewerTool();
        builder.Services.AddMermaidTool();

        configure?.Invoke(builder);

        // DEV NOTE: TryAdd* registers only if nothing is registered yet for that type. The Desktop launcher
        // registers its own AppInfo (channel Desktop) in `configure` above, so this default does not replace it.
        builder.Services.TryAddSingleton(CreateAppInfo(
            Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ? AppChannel.Docker : AppChannel.Web));

        // Updates: Desktop registers its Velopack updater in `configure`; web and Docker only report new releases.
        builder.Services.AddHttpClient(GitHubReleaseUpdateService.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(20));
        builder.Services.TryAddSingleton<IUpdateService, GitHubReleaseUpdateService>();
        builder.Services.AddHostedService<UpdateCheckAtLaunch>();

        var app = builder.Build();

        // ---- Middleware pipeline (order matters) ---------------------------------------------------
        // DEV NOTE: each Use*/Map* adds a stage that every request passes through in order, exactly like
        // chaining http.Handler wrappers in Go or app.use() in Express.
        // First: refuse requests from other web pages (Origin), and on the desktop anything without the launch cookie.
        app.UseLocalRequestGuard();
        app.UseAntiforgery();

        // Serves wwwroot of this app and every referenced Razor Class Library (/_content/devtools-ui/...),
        // with compression and fingerprinting, from a manifest generated at build time.
        app.MapStaticAssets();

        app.MapHealthChecks("/health");
        app.MapOpenApi(); // GET /openapi/v1.json
        app.MapTrackerApi(); // /api/items, /api/captures

        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        return app;
    }

    /// <summary>Version, channel, OS and database path, as shown in Settings.</summary>
    public static AppInfo CreateAppInfo(AppChannel channel)
    {
        var os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
        var platform = $"{os} {RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";

        return new AppInfo(ProductVersion(), channel, platform, DataPaths.DatabasePath(DataPaths.ResolveDataDirectory()));
    }

    /// <summary>Product version without build metadata: "0.1.0".</summary>
    // InformationalVersion is "0.1.0+<git sha>" when SourceLink adds the commit; keep the part before '+'.
    public static string ProductVersion() =>
        typeof(DevToolsHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev";
}
