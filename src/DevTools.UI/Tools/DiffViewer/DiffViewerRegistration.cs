using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.DiffViewer;

/// <summary>The one line the host needs for the Diff Viewer.</summary>
public static class DiffViewerRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddDiffViewerTool(this IServiceCollection services)
    {
        services.TryAddScoped<DiffInterop>();
        services.AddTool<DiffViewerTool>();
        return services;
    }
}
