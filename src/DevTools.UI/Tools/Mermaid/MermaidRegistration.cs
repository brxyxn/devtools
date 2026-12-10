using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.Mermaid;

/// <summary>The one line the host needs for the Mermaid Editor.</summary>
public static class MermaidRegistration
{
    /// <summary>
    /// Registers the page's JS interop (one per browser tab) and the tool module. The diagrams themselves need an
    /// <see cref="Core.Mermaid.IDiagramRepository"/>, which <c>AddDevToolsData</c> provides (SQLite).
    /// </summary>
    public static IServiceCollection AddMermaidTool(this IServiceCollection services)
    {
        services.TryAddScoped<MermaidInterop>();
        services.AddTool<MermaidTool>();
        return services;
    }
}
