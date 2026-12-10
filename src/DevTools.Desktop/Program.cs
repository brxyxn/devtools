using System.Net;
using System.Net.Sockets;
using DevTools.Core.Shell;
using DevTools.Core.Updates;
using DevTools.Web;
using DevTools.Web.Security;
using Photino.NET;
using Velopack;

namespace DevTools.Desktop;

public static class Program
{
    // DEV NOTE: [STAThread] — Windows UI (WebView2) needs a single-threaded-apartment main thread. Attributes
    // cannot go on top-level statements, hence a classic static Main here (Go: `func main()`).
    // Main is deliberately not async: after an `await` the code could resume on another thread (not STA).
    [STAThread]
    public static void Main(string[] args)
    {
        // DEV NOTE: Velopack must run first. The installer, updater and uninstaller start this exe with special
        // arguments (create shortcuts, remove them, …); Run() handles those and exits before any window opens. On a
        // normal start it applies an update that was downloaded but not installed yet, then returns.
        VelopackApp.Build().Run();

        // A new secret per launch: only this window gets it, so pages in the user's browser cannot use the app.
        var launchToken = LaunchToken.Create();
        var (app, port) = StartHost(args, launchToken);

        var window = new PhotinoWindow()
            .SetTitle("DevTools")
            .SetUseOsDefaultSize(false)
            .SetSize(1280, 820)
            .SetMinSize(400, 480)
            .Center()
            .SetDevToolsEnabled(app.Environment.IsDevelopment())
            .SetContextMenuEnabled(app.Environment.IsDevelopment())
            .SetMediaStreamEnabled(true)
            .SetGrantBrowserPermissions(true)
            .SetUserAgent(UserAgent())
            .Load(new Uri($"http://localhost:{port}{LocalRequestGuard.LaunchPath(launchToken)}"));

        // Windows: the title bar and Alt+Tab icon. macOS takes the Dock icon from the .app bundle (Info.plist's
        // CFBundleIconFile), so nothing is set there; Photino's macOS SetIconFile only sets a title-bar proxy icon.
        var icon = Path.Combine(AppContext.BaseDirectory, "icons", "DevTools.ico");
        if (OperatingSystem.IsWindows() && File.Exists(icon))
        {
            window.SetIconFile(icon);
        }

        // Two ways out, one shutdown. Closing the window returns from WaitForClose. Quitting on macOS (⌘Q, the
        // menu, the Dock) calls exit() from inside the run loop instead, so WaitForClose never returns: the
        // termination hook runs the same shutdown first.
        var shutDown = false;
        void ShutDown()
        {
            // Both callers run on the main thread, and the quit hook's exit() follows right after; the flag only
            // keeps a second call from disposing twice.
            if (shutDown)
            {
                return;
            }

            shutDown = true;
            StopHost(app);
        }

        if (OperatingSystem.IsMacOS())
        {
            MacAppTermination.Register(ShutDown);
        }

        window.WaitForClose();
        ShutDown();
    }

    // Stops the host (hosted services, Kestrel, open Blazor circuits) and then disposes it. Disposing matters as much
    // as stopping: it disposes the singletons, including the loaded Whisper model. If that model is still loaded when
    // the process exits, ggml's Metal backend aborts in its C++ static destructor (GGML_ASSERT on its residency sets)
    // and macOS shows a crash report.
    private static void StopHost(WebApplication app)
    {
        app.StopAsync().GetAwaiter().GetResult();
        // DEV NOTE: DisposeAsync, not Dispose: a container holding IAsyncDisposable-only services throws on a
        // synchronous Dispose. Like `await using` in TS (Symbol.asyncDispose), here waited on synchronously.
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    // Picks a free port and starts the host on it. GetFreeLoopbackPort releases the port before Kestrel binds it,
    // so another process can grab it in between; then Kestrel fails with "address in use" and we try a new port.
    private static (WebApplication App, int Port) StartHost(string[] args, LaunchToken launchToken)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var port = GetFreeLoopbackPort();
            var app = DevToolsHost.Build(
                new WebApplicationOptions
                {
                    Args = args,
                    // Installed apps start with an unpredictable working directory (Start menu, Finder, the
                    // updater), so resolve files relative to the executable, not to the current directory.
                    ContentRootPath = AppContext.BaseDirectory,
                },
                builder =>
                {
                    // "localhost" on both IPv4 and IPv6 loopback. Spike 1: WKWebView only treats the page as a
                    // secure context (needed for the microphone) when the origin is exactly http://localhost.
                    builder.WebHost.ConfigureKestrel(k => k.ListenLocalhost(port));
                    builder.Services.AddSingleton(DevToolsHost.CreateAppInfo(AppChannel.Desktop));
                    builder.Services.AddSingleton<IUpdateService, VelopackUpdateService>();
                    builder.Services.AddSingleton(launchToken);
                });

            try
            {
                // DEV NOTE: .GetAwaiter().GetResult() blocks until the Task finishes — the synchronous way to wait
                // for async work. Fine at startup; avoid it in request handlers (it ties up a thread).
                app.StartAsync().GetAwaiter().GetResult();
                return (app, port);
            }
            // DEV NOTE: `catch (X ex) when (condition)` is an exception filter: the catch only applies when the
            // condition is true, otherwise the exception keeps propagating untouched. Kestrel wraps the socket
            // error in an IOException whose inner exception is AddressInUseException.
            catch (IOException ex) when (attempt < attempts && ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
            {
                ((IDisposable)app).Dispose();
            }
        }
    }

    // Photino's default user agent is just "Photino WebView" (spike 1). Monaco reads navigator.userAgent to decide
    // whether it runs on a Mac (it looks for "Macintosh"); without it, every editor shortcut on macOS would expect
    // Ctrl instead of ⌘ (⌘Z would not even undo). So name the OS the way browsers do, and keep "Photino WebView"
    // at the end so the window is still recognisable.
    private static string UserAgent()
    {
        var os = OperatingSystem.IsMacOS() ? "Macintosh; Mac OS X"
            : OperatingSystem.IsWindows() ? "Windows NT 10.0; Win64; x64"
            : "X11; Linux x86_64";
        return $"Mozilla/5.0 ({os}) DevTools Photino WebView";
    }

    // Asks the OS for a free port, then releases it for Kestrel (see StartHost for the retry).
    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
