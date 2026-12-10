using DevTools.AI;
using DevTools.AI.Voice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevTools.UI.Tools.Tracker;

/// <summary>The one line the host needs for the Daily Tracker: its services, its page interop and the tool entry.</summary>
public static class TrackerRegistration
{
    /// <summary>Registers the tracker services (AI, captures, voice), the per-tab JS interop and the tool module.</summary>
    // DEV NOTE: a tool that needs services of its own wraps AddTool in its own extension method, so the host still
    // adds it with one call — the C# equivalent of a Go package exposing a single `Register(mux, deps)` function.
    public static IServiceCollection AddTrackerTool(this IServiceCollection services, VoiceOptions voice)
    {
        services.AddDevToolsTracker(voice);
        services.TryAddScoped<TrackerInterop>();
        services.AddTool<TrackerTool>();
        return services;
    }
}
