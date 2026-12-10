using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.JsonViewer;

/// <summary>The one line the host needs for the JSON Viewer.</summary>
public static class JsonViewerRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddJsonViewerTool(this IServiceCollection services)
    {
        services.TryAddScoped<ViewerInterop>();
        services.AddTool<JsonViewerTool>();
        return services;
    }
}
