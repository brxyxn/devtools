using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.JsonMinifier;

/// <summary>The one line the host needs for the JSON Minifier.</summary>
public static class JsonMinifierRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddJsonMinifierTool(this IServiceCollection services)
    {
        services.TryAddScoped<MinifierInterop>();
        services.AddTool<JsonMinifierTool>();
        return services;
    }
}
