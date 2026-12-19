using MedicalTrading.Application.Backup;

namespace MedicalTrading.Api.Backup;

/// <summary>
/// Runs the daily backup at the configured time (Main Computer local time) while the API service runs, and a missed
/// backup at start-up or right after a valid folder is saved (plan 01 §2). Wakes immediately when settings change.
/// </summary>
internal sealed class BackupScheduler(BackupCoordinator coordinator, TimeProvider clock, ILogger<BackupScheduler> logger)
    : BackgroundService
{
    // Re-plan at least this often, so a change of the PC clock or of daylight-saving time is picked up.
    private static readonly TimeSpan MaxSleep = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the API finish starting (and the database initialize) first.
        await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var changed = coordinator.SettingsChanged;
            try
            {
                var now = clock.GetUtcNow().UtcDateTime;
                if (coordinator.TakeDueRun(now))
                {
                    logger.LogInformation("Starting the daily backup");
                    await coordinator.RunAutomaticAsync(stoppingToken);
                    continue;
                }

                var next = coordinator.NextRunUtc(now);
                var sleep = next is null ? MaxSleep : TimeSpan.FromTicks(Math.Min((next.Value - now).Ticks, MaxSleep.Ticks));
                await Task.WhenAny(Task.Delay(sleep < TimeSpan.Zero ? TimeSpan.Zero : sleep, clock, stoppingToken), changed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Never let the scheduler die: log, wait a little, and plan again.
                logger.LogError(ex, "The backup scheduler failed; retrying in one minute");
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            }
        }
    }
}
