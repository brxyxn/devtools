using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.Uuid;

/// <summary>The one line the host needs for the UUID Generator.</summary>
public static class UuidRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab), the clock v7 reads, and the tool module.</summary>
    public static IServiceCollection AddUuidTool(this IServiceCollection services)
    {
        // TryAdd: the tracker (or a test) may have registered a clock already; the first one wins.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<UuidInterop>();
        services.AddTool<UuidTool>();
        return services;
    }
}
