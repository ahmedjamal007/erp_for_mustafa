using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MedicalTrading.Api.Notifications;

/// <summary>
/// Live connection to each signed-in desktop (plan 07, instant delivery). The server only sends "changed"; each client then
/// reads its own notifications through the normal API, so permissions are applied exactly as before.
/// </summary>
[Authorize]
public sealed class NotificationHub : Hub;

/// <summary>Broadcasts "changed" after notifications are committed. Fire and forget: a missed signal is caught by the 30-second check.</summary>
internal sealed class NotificationHubSignal(IHubContext<NotificationHub> hub, ILogger<NotificationHubSignal> logger) : INotificationSignal
{
    public void Changed() =>
        _ = hub.Clients.All.SendAsync(ApiRoutes.Notifications.ChangedEvent).ContinueWith(
            t => logger.LogWarning(t.Exception, "Could not send the notifications signal"), TaskContinuationOptions.OnlyOnFaulted);
}
