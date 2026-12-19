namespace MedicalTrading.Contracts.Notifications;

public enum NotificationTypeDto
{
    AdjustmentPendingApproval = 1,
    AdjustmentDecided = 2,
    LowStock = 10,
    ExpiringStock = 11,
    BackupProblem = 20,
    ExchangeRateNotSet = 21,
    SupplierInvoicesDue = 30,
    PendingInvoicesBeforeClosing = 40,
    PendingInvoicesFromYesterday = 41,
}

public enum NotificationSeverityDto { Info = 1, Warning = 2, Critical = 3 }

/// <summary>
/// A notification as seen by the current user. The client builds the text from <see cref="Type"/> and <see cref="Values"/>
/// in its own language.
/// </summary>
public record NotificationDto(
    long Id,
    NotificationTypeDto Type,
    NotificationSeverityDto Severity,
    IReadOnlyDictionary<string, string> Values,
    string? EntityType,
    long? EntityId,
    DateTime CreatedAtUtc,
    bool IsRead,
    bool IsClosed,
    DateTime? ClosedAtUtc,
    string? ClosedBy,
    string? ClosedNote);

/// <param name="OpenApprovals">Items waiting for this user's approval.</param>
/// <param name="LatestId">The newest notification this user can see (the client compares it to find new ones).</param>
public record NotificationSummaryDto(int UnreadCount, int OpenApprovals, long LatestId);
