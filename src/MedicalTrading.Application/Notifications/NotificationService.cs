using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Notifications;
using MedicalTrading.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Notifications;

/// <summary>
/// Used by other modules to raise and close notifications. Changes are added to the caller's unit of work and saved with the
/// caller's own SaveChanges, inside its transaction: a notification exists exactly when its cause was saved (plan 07 §3).
/// </summary>
public interface INotificationSink
{
    /// <summary>For everyone holding <paramref name="permission"/> (when they read).</summary>
    void NotifyPermission(NotificationType type, NotificationSeverity severity, string permission, IReadOnlyDictionary<string, string> values,
        string? entityType = null, long? entityId = null, string? dedupKey = null);

    /// <summary>For one user.</summary>
    void NotifyUser(NotificationType type, NotificationSeverity severity, long userId, IReadOnlyDictionary<string, string> values,
        string? entityType = null, long? entityId = null);

    /// <summary>Closes the open notifications of this type about this item, for everyone (plan 07 N4).</summary>
    Task CloseForEntityAsync(NotificationType type, string entityType, long entityId, string? note, CancellationToken cancellationToken);

    /// <summary>Closes every open notification of this type (e.g. the backup alert after a successful backup).</summary>
    Task CloseTypeAsync(NotificationType type, string? note, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string dedupKey, CancellationToken cancellationToken);
}

public interface INotificationService
{
    Task<IReadOnlyList<NotificationDto>> GetAsync(bool unreadOnly, int take, long? afterId, CancellationToken cancellationToken = default);
    Task<NotificationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);
    Task MarkReadAsync(long id, CancellationToken cancellationToken = default);
    Task MarkAllReadAsync(CancellationToken cancellationToken = default);
}

internal sealed class NotificationService(IApplicationDbContext db, ICurrentUser user, IUserAccessService access, TimeProvider clock)
    : INotificationSink, INotificationService
{
    public const int MaxTake = 200;
    public static readonly NotificationType[] ApprovalTypes = [NotificationType.AdjustmentPendingApproval];

    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    // ------------------------------------------------------------ sink

    public void NotifyPermission(NotificationType type, NotificationSeverity severity, string permission, IReadOnlyDictionary<string, string> values,
        string? entityType = null, long? entityId = null, string? dedupKey = null)
    {
        var n = New(type, severity, values, entityType, entityId);
        n.RequiredPermission = permission;
        n.DedupKey = dedupKey;
        db.Notifications.Add(n);
    }

    public void NotifyUser(NotificationType type, NotificationSeverity severity, long userId, IReadOnlyDictionary<string, string> values,
        string? entityType = null, long? entityId = null)
    {
        var n = New(type, severity, values, entityType, entityId);
        n.TargetUserId = userId;
        db.Notifications.Add(n);
    }

    public async Task CloseForEntityAsync(NotificationType type, string entityType, long entityId, string? note, CancellationToken cancellationToken)
    {
        foreach (var n in await db.Notifications
                     .Where(n => n.Type == type && n.EntityType == entityType && n.EntityId == entityId && n.ClosedAtUtc == null)
                     .ToListAsync(cancellationToken))
            Close(n, note);
    }

    public async Task CloseTypeAsync(NotificationType type, string? note, CancellationToken cancellationToken)
    {
        foreach (var n in await db.Notifications.Where(n => n.Type == type && n.ClosedAtUtc == null).ToListAsync(cancellationToken))
            Close(n, note);
    }

    public Task<bool> ExistsAsync(string dedupKey, CancellationToken cancellationToken) =>
        db.Notifications.AnyAsync(n => n.DedupKey == dedupKey, cancellationToken);

    private void Close(Notification n, string? note)
    {
        n.ClosedAtUtc = UtcNow;
        n.ClosedByUserId = user.UserId;
        n.ClosedNote = note is { Length: > Notification.ClosedNoteMaxLength } ? note[..Notification.ClosedNoteMaxLength] : note;
    }

    private Notification New(NotificationType type, NotificationSeverity severity, IReadOnlyDictionary<string, string> values,
        string? entityType, long? entityId) => new()
    {
        Type = type,
        Severity = severity,
        ValuesJson = values.Count == 0 ? null : JsonSerializer.Serialize(values),
        EntityType = entityType,
        EntityId = entityId,
        CreatedAtUtc = UtcNow,
    };

    // ------------------------------------------------------------ reading

    /// <summary>The notifications this user may see now: addressed to them, or to a permission they hold (plan 07 §3).</summary>
    private async Task<IQueryable<Notification>> VisibleAsync(CancellationToken cancellationToken)
    {
        var userId = user.UserId ?? throw new AuthenticationFailedException("Not signed in.");
        var permissions = (await access.GetAsync(userId, cancellationToken))?.Permissions.ToList() ?? [];
        return db.Notifications.AsNoTracking()
            .Where(n => n.TargetUserId == userId || (n.RequiredPermission != null && permissions.Contains(n.RequiredPermission)));
    }

    private IQueryable<Notification> Unread(IQueryable<Notification> visible, long userId) =>
        visible.Where(n => n.ClosedAtUtc == null && !db.NotificationReads.Any(r => r.NotificationId == n.Id && r.UserId == userId));

    public async Task<IReadOnlyList<NotificationDto>> GetAsync(bool unreadOnly, int take, long? afterId, CancellationToken cancellationToken = default)
    {
        var userId = user.UserId ?? throw new AuthenticationFailedException("Not signed in.");
        var query = await VisibleAsync(cancellationToken);
        if (unreadOnly) query = Unread(query, userId);
        if (afterId is { } after) query = query.Where(n => n.Id > after);

        var rows = await (from n in query
                          join u in db.Users.IgnoreQueryFilters().AsNoTracking() on n.ClosedByUserId equals u.Id into closers
                          from u in closers.DefaultIfEmpty()
                          orderby n.Id descending
                          select new
                          {
                              n,
                              ClosedBy = u == null ? null : u.FullName,
                              IsRead = db.NotificationReads.Any(r => r.NotificationId == n.Id && r.UserId == userId),
                          })
            .Take(Math.Clamp(take, 1, MaxTake))
            .ToListAsync(cancellationToken);

        return [.. rows.Select(r => new NotificationDto(
            r.n.Id, (NotificationTypeDto)r.n.Type, (NotificationSeverityDto)r.n.Severity,
            r.n.ValuesJson is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(r.n.ValuesJson)!,
            r.n.EntityType, r.n.EntityId, r.n.CreatedAtUtc, r.IsRead, r.n.ClosedAtUtc != null, r.n.ClosedAtUtc, r.ClosedBy, r.n.ClosedNote))];
    }

    public async Task<NotificationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var userId = user.UserId ?? throw new AuthenticationFailedException("Not signed in.");
        var visible = await VisibleAsync(cancellationToken);
        var unread = await Unread(visible, userId).CountAsync(cancellationToken);
        var approvals = await visible.Where(n => ApprovalTypes.Contains(n.Type) && n.ClosedAtUtc == null).CountAsync(cancellationToken);
        var latest = await visible.MaxAsync(n => (long?)n.Id, cancellationToken) ?? 0;
        return new NotificationSummaryDto(unread, approvals, latest);
    }

    public async Task MarkReadAsync(long id, CancellationToken cancellationToken = default)
    {
        var userId = user.UserId ?? throw new AuthenticationFailedException("Not signed in.");
        var visible = await VisibleAsync(cancellationToken);
        if (!await visible.AnyAsync(n => n.Id == id, cancellationToken))
            throw new NotFoundException("Notification", id);
        if (!await db.NotificationReads.AnyAsync(r => r.NotificationId == id && r.UserId == userId, cancellationToken))
        {
            db.NotificationReads.Add(new NotificationRead { NotificationId = id, UserId = userId, ReadAtUtc = UtcNow });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        var userId = user.UserId ?? throw new AuthenticationFailedException("Not signed in.");
        var ids = await Unread(await VisibleAsync(cancellationToken), userId).Select(n => n.Id).ToListAsync(cancellationToken);
        var now = UtcNow;
        foreach (var id in ids)
            db.NotificationReads.Add(new NotificationRead { NotificationId = id, UserId = userId, ReadAtUtc = now });
        if (ids.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
    }
}
