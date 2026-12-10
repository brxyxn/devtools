using DevTools.Core.Shell;
using DevTools.UI.Editor;
using DevTools.UI.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI;

/// <summary>DI registrations for the UI: the shell services and the tool registration helper.</summary>
// DEV NOTE: `this IServiceCollection services` makes these *extension methods*: they are called as if they were
// methods of IServiceCollection (`services.AddTool<DiffTool>()`). Go has no equivalent; TS would need a
// prototype patch. It is how every ASP.NET Core library offers its `AddXyz()` setup call.
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the shell: registry, per-tab state, commands, JS interop (shell and code editor) and toasts.</summary>
    public static IServiceCollection AddDevToolsShell(this IServiceCollection services)
    {
        // Singleton: one registry for the whole process. Scoped: one per browser tab (Blazor circuit).
        services.TryAddSingleton<ToolRegistry>();
        services.TryAddScoped<ShellState>();
        services.TryAddScoped<ShellInterop>();
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<ShellCommands>();
        services.TryAddScoped<EditorInterop>();
        return services;
    }

    /// <summary>Adds a tool to the sidebar, palette, shortcut help and Home. The only line a new tool needs outside its own folder.</summary>
    // DEV NOTE: `where T : class, IToolModule` is a generic constraint — TS's `<T extends IToolModule>`.
    public static IServiceCollection AddTool<T>(this IServiceCollection services)
        where T : class, IToolModule
    {
        services.AddSingleton<IToolModule, T>();
        return services;
    }
}
