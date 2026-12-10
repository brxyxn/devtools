using DevTools.Core.Tracker;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTools.AI;

/// <summary>
/// v1.15.0: moves items still Doing on an earlier day to today, at startup and whenever the local day changes while
/// the app runs. Their clocks are not touched: a session that spans midnight is split by day when it is read.
/// </summary>
// DEV NOTE: a BackgroundService is a long-running goroutine owned by the host: ExecuteAsync starts after the hosted
// services registered before it (the database migration runs first) and stoppingToken is cancelled on shutdown,
// like the ctx of a Go worker. Task.Delay with a TimeProvider lets a test's fake clock decide when the wait ends.
public sealed class TrackerDayWorker(TrackerService tracker, TimeProvider clock, ILogger<TrackerDayWorker> logger) : BackgroundService
{
    // A machine that sleeps through midnight wakes with the delay still running; re-checking at least this often
    // catches the new day soon after it wakes.
    private static readonly TimeSpan _maxWait = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateOnly? lastRun = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var today = tracker.Today;
            if (lastRun != today)
            {
                await CarryOverAsync(stoppingToken);
                lastRun = today;
            }

            var midnight = TrackerDays.ToUtc(today.AddDays(1), TimeOnly.MinValue, clock);
            var untilMidnight = midnight - clock.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(1);
            var wait = untilMidnight < _maxWait ? untilMidnight : _maxWait;
            try
            {
                await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task CarryOverAsync(CancellationToken ct)
    {
        try
        {
            var moved = await tracker.CarryOverDoingAsync(ct);
            if (moved.Count > 0)
            {
                logger.LogInformation("Moved {Count} Doing item(s) from earlier days to today", moved.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never stop the app over it: the next day change tries again.
            logger.LogWarning(ex, "Moving Doing items to today failed");
        }
    }
}
