using DevTools.Core.Settings;
using DevTools.Core.Updates;

namespace DevTools.Web.Updates;

/// <summary>
/// The quiet check at launch (Settings → Updates → "Check automatically at launch", on by default). Skipped in
/// Development, where the app runs from source and every restart would ask GitHub again.
/// </summary>
// DEV NOTE: a BackgroundService is a long-running task the host starts with the app and cancels on shutdown —
// a goroutine started from main() with a ctx, but owned and awaited by the host.
public sealed class UpdateCheckAtLaunch(
    IUpdateService updates,
    ISettingsStore settings,
    IHostEnvironment environment,
    ILogger<UpdateCheckAtLaunch> logger) : BackgroundService
{
    /// <summary>Let the window open and the database settle before going to the network.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        try
        {
            await Task.Delay(Delay, stoppingToken);
            await updates.LoadAsync(stoppingToken);
            if (!await settings.GetAsync(SettingKeys.UpdatesCheckAtLaunch, true, stoppingToken))
            {
                return;
            }

            await updates.CheckAsync(stoppingToken);
            if (updates.State.Status == UpdateStatus.Failed)
            {
                logger.LogInformation("Update check at launch failed: {Message}", updates.State.Message);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The app closed within the delay.
        }
    }
}
