using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.Base64;

/// <summary>The one line the host needs for the Base64 tool.</summary>
public static class Base64Registration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddBase64Tool(this IServiceCollection services)
    {
        services.TryAddScoped<Base64Interop>();
        services.AddTool<Base64Tool>();
        return services;
    }
}
