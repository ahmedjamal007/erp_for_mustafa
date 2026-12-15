using MedicalTrading.Application.Notifications;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Notifications;

/// <summary>The current user's notifications (plan 07). Any signed-in user; each sees only what is addressed to them or to a permission they hold.</summary>
public sealed class NotificationsController(INotificationService notifications) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Notifications.Prefix)]
    public Task<IReadOnlyList<NotificationDto>> List([FromQuery] bool unreadOnly, [FromQuery] int take = 50, [FromQuery] long? afterId = null,
        CancellationToken ct = default) => notifications.GetAsync(unreadOnly, take, afterId, ct);

    [HttpGet(ApiRoutes.Notifications.Summary)]
    public Task<NotificationSummaryDto> Summary(CancellationToken ct) => notifications.GetSummaryAsync(ct);

    [HttpPost(ApiRoutes.Notifications.Read)]
    public async Task<IActionResult> Read(long id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost(ApiRoutes.Notifications.ReadAll)]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(ct);
        return NoContent();
    }
}
