using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.JsonNormalizer;

/// <summary>The one line the host needs for the JSON Normalizer.</summary>
public static class JsonNormalizerRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddJsonNormalizerTool(this IServiceCollection services)
    {
        services.TryAddScoped<NormalizerInterop>();
        services.AddTool<JsonNormalizerTool>();
        return services;
    }
}
