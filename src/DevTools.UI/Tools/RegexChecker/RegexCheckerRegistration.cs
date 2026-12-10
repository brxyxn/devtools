using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.RegexChecker;

/// <summary>The one line the host needs for the Regex Checker.</summary>
public static class RegexCheckerRegistration
{
    /// <summary>Registers the page's JS interop (one per browser tab) and the tool module.</summary>
    public static IServiceCollection AddRegexCheckerTool(this IServiceCollection services)
    {
        services.TryAddScoped<RegexInterop>();
        services.AddTool<RegexCheckerTool>();
        return services;
    }
}
