using MedicalTrading.Application.Notifications;

namespace MedicalTrading.Api.Notifications;

/// <summary>
/// Creates the daily stock and exchange-rate alerts at API start-up and every day at <see cref="DailyTime"/> (Main Computer time),
/// and deletes old notifications (plan 07 N6, N7). Alerts are created at most once a day, so extra runs change nothing.
/// </summary>
internal sealed class NotificationScheduler(IServiceScopeFactory scopes, TimeProvider clock, ILogger<NotificationScheduler> logger)
    : BackgroundService
{
    public static readonly TimeOnly DailyTime = new(9, 0);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), clock, stoppingToken); // let the database initialize first
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var alerts = scope.ServiceProvider.GetRequiredService<IDailyAlerts>();
                await alerts.RunAsync(stoppingToken);
                var purged = await alerts.PurgeAsync(stoppingToken);
                if (purged > 0) logger.LogInformation("Deleted {Count} old notifications", purged);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily notification check failed; it runs again at the next scheduled time");
            }

            var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, clock.LocalTimeZone);
            var next = nowLocal.Date + DailyTime.ToTimeSpan();
            if (next <= nowLocal) next = next.AddDays(1);
            // Wake at least hourly so a changed PC clock or a missed run is corrected.
            var wait = TimeSpan.FromTicks(Math.Min((next - nowLocal).Ticks, TimeSpan.FromHours(1).Ticks));
            try { await Task.Delay(wait, clock, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
