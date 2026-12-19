using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Notifications;

public enum NotificationType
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

public enum NotificationSeverity
{
    Info = 1,
    Warning = 2,
    Critical = 3,
}

/// <summary>
/// A message for one user (<see cref="TargetUserId"/>) or for everyone holding a permission (<see cref="RequiredPermission"/>,
/// decided when reading, plan 07 §3). The text is built by the client from <see cref="Type"/> and <see cref="ValuesJson"/>,
/// so it appears in the reader's language. System messages, not business records: not copied into the audit log.
/// </summary>
public class Notification : Entity
{
    public const int PermissionMaxLength = 100;
    public const int EntityTypeMaxLength = 50;
    public const int DedupKeyMaxLength = 100;
    public const int ClosedNoteMaxLength = 200;

    public NotificationType Type { get; set; }
    public NotificationSeverity Severity { get; set; }

    /// <summary>The values used in the text, e.g. {"number":"ADJ-000012","reason":"Damaged"}.</summary>
    public string? ValuesJson { get; set; }

    public long? TargetUserId { get; set; }
    public string? RequiredPermission { get; set; }

    /// <summary>What clicking the notification opens, e.g. "StockAdjustment" / 12.</summary>
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }

    /// <summary>Prevents duplicates of daily / state alerts, e.g. "LowStock:2026-12-15".</summary>
    public string? DedupKey { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Set when the cause is handled (e.g. the adjustment was decided): it leaves everyone's unread list.</summary>
    public DateTime? ClosedAtUtc { get; set; }
    public long? ClosedByUserId { get; set; }
    public string? ClosedNote { get; set; }
}

/// <summary>That a user has read a notification.</summary>
public class NotificationRead
{
    public long NotificationId { get; set; }
    public long UserId { get; set; }
    public DateTime ReadAtUtc { get; set; }
}
