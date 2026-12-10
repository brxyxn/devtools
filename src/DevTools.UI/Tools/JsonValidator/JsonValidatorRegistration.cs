using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.JsonValidator;

/// <summary>The one line the host needs for the JSON Validator.</summary>
public static class JsonValidatorRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddJsonValidatorTool(this IServiceCollection services)
    {
        services.TryAddScoped<ValidatorInterop>();
        services.AddTool<JsonValidatorTool>();
        return services;
    }
}
