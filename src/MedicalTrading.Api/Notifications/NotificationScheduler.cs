using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Sales;

namespace MedicalTrading.Api.Notifications;

/// <summary>
/// Creates the daily stock and exchange-rate alerts at API start-up and every day at <see cref="DailyTime"/> (Main Computer time),
/// and deletes old notifications (plan 07 N6, N7). Alerts are created at most once a day, so extra runs change nothing.
/// Also the pending-invoice reminders (plan 13): it wakes at (backup time − 2 h) for the "before closing" one.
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
            DateTime? reminderUtc = null;
            try
            {
                using (var pendingScope = scopes.CreateScope())
                {
                    var pending = pendingScope.ServiceProvider.GetRequiredService<IPendingInvoiceAlerts>();
                    await pending.RunAsync(stoppingToken);
                    reminderUtc = pending.NextReminderUtc(clock.GetUtcNow().UtcDateTime);
                }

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
            // Wake at least hourly so a changed PC clock or a missed run is corrected, and at the pending-invoice reminder time.
            var wait = TimeSpan.FromTicks(Math.Min((next - nowLocal).Ticks, TimeSpan.FromHours(1).Ticks));
            if (reminderUtc is { } r && r - clock.GetUtcNow().UtcDateTime is var untilReminder && untilReminder > TimeSpan.Zero && untilReminder < wait)
                wait = untilReminder + TimeSpan.FromSeconds(5);
            try { await Task.Delay(wait, clock, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
