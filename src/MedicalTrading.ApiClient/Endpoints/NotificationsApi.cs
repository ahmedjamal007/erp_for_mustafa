using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Notifications;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>The signed-in user's notifications (plan 07).</summary>
public sealed class NotificationsApi(ApiConnection api)
{
    public Task<NotificationSummaryDto> GetSummaryAsync(CancellationToken ct = default) =>
        api.GetAsync<NotificationSummaryDto>(ApiRoutes.Notifications.Summary, ct);

    public Task<IReadOnlyList<NotificationDto>> GetAsync(bool unreadOnly = false, int take = 50, long? afterId = null, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<NotificationDto>>(ApiRoutes.Notifications.Prefix + "?unreadOnly=" + (unreadOnly ? "true" : "false")
            + "&take=" + take.ToString(CultureInfo.InvariantCulture) + (afterId is { } a ? "&afterId=" + a.ToString(CultureInfo.InvariantCulture) : ""), ct);

    public Task MarkReadAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object>(ApiRoutes.WithId(ApiRoutes.Notifications.Read, id), new { }, ct);

    public Task MarkAllReadAsync(CancellationToken ct = default) =>
        api.PostAsync<object>(ApiRoutes.Notifications.ReadAll, new { }, ct);
}
