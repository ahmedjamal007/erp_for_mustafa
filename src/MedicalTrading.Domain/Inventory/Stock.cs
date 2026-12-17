using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Inventory;

/// <summary>
/// A quantity of one product with one expiry date, an optional batch number and its own buying price (plan 06 §2).
/// Same product + batch number + expiry = same batch; receiving it at another price makes the cost a weighted average.
/// Batches are never deleted (they are referenced by movements), even when empty.
/// </summary>
public class StockBatch : AuditableEntity
{
    public const int BatchNoMaxLength = 50;

    /// <summary>
    /// Stored for products without an expiry date. A real value (not NULL) keeps the unique key product + batch + expiry
    /// working in MySQL; it sorts after every real date and is never "expired" or "expiring soon".
    /// </summary>
    public static readonly DateOnly NoExpiry = DateOnly.MaxValue;

    public long ProductId { get; set; }
    public Product? Product { get; set; }

    /// <summary>Empty when the item has no batch number (kept non-null so the unique key works in MySQL).</summary>
    public string BatchNo { get; set; } = "";

    /// <summary><see cref="NoExpiry"/> for products without an expiry date.</summary>
    public DateOnly ExpiryDate { get; set; }

    public bool HasExpiry => ExpiryDate != NoExpiry;

    /// <summary>The expiry date for display and DTOs: null when the product has none.</summary>
    public static DateOnly? Shown(DateOnly stored) => stored == NoExpiry ? null : stored;

    /// <summary>Buying price per piece in SDG (weighted average of what was received into this batch).</summary>
    public decimal UnitCostSdg { get; set; }

    /// <summary>
    /// Changed only together with a <see cref="StockMovement"/> (the quantity's own audit trail), so it is not
    /// copied into the general audit log as well.
    /// </summary>
    [NotAudited]
    public int QuantityOnHand { get; set; }

    public DateTime FirstReceivedAtUtc { get; set; }

    public ExpiryState StateOn(DateOnly today, int warningDays) =>
        !HasExpiry ? ExpiryState.Ok
        : ExpiryDate < today ? ExpiryState.Expired
        : ExpiryDate <= today.AddDays(warningDays) ? ExpiryState.ExpiringSoon
        : ExpiryState.Ok;
}

public enum ExpiryState
{
    Ok = 0,
    ExpiringSoon = 1,
    Expired = 2,
}

public enum StockMovementType
{
    Opening = 1,
    Receipt = 2,
    AdjustmentIn = 3,
    AdjustmentOut = 4,
    Sale = 10,
    SaleReturn = 11,
    Purchase = 20,
    PurchaseReturn = 21,
}

/// <summary>One change of a batch quantity. Append-only: the product movement card (كارت صنف) and stock reports read it.</summary>
public class StockMovement : Entity
{
    public const int DocumentNumberMaxLength = 30;

    public long BatchId { get; set; }
    public long ProductId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public StockMovementType Type { get; set; }

    /// <summary>Positive = into stock, negative = out of stock.</summary>
    public int Quantity { get; set; }

    /// <summary>The batch cost at the moment of the movement (for profit and stock value).</summary>
    public decimal UnitCostSdg { get; set; }

    /// <summary>The batch quantity after this movement.</summary>
    public int BatchBalanceAfter { get; set; }

    /// <summary>The source document, e.g. "StockReceipt" / 12 / "SR-000012".</summary>
    public required string DocumentType { get; set; }
    public long DocumentId { get; set; }
    public string? DocumentNumber { get; set; }

    public long? UserId { get; set; }
}

public enum StockReceiptKind
{
    /// <summary>Stock that existed when the system started (Excel import or form).</summary>
    Opening = 1,
    Receipt = 2,
}

/// <summary>Stock coming in from the Inventory module (plan 06 §4). Posted when saved.</summary>
public class StockReceipt : AuditableEntity
{
    public const int NotesMaxLength = 500;

    public required string Number { get; set; }
    public StockReceiptKind Kind { get; set; }
    public DateOnly ReceiptDate { get; set; }
    public string? Notes { get; set; }

    /// <summary>Sent by the client: a second request with the same id returns the first receipt instead of saving twice.</summary>
    public Guid RequestId { get; set; }

    public ICollection<StockReceiptLine> Lines { get; set; } = [];
}

public class StockReceiptLine : AuditableEntity
{
    public long StockReceiptId { get; set; }
    public int LineNo { get; set; }
    public long ProductId { get; set; }
    public long BatchId { get; set; }
    public StockBatch? Batch { get; set; }
    public string BatchNo { get; set; } = "";
    public DateOnly ExpiryDate { get; set; }
    public int Quantity { get; set; }
    public decimal UnitCostSdg { get; set; }

    /// <summary>The selling price entered on the receipt (plan 12 §2); null for receipts saved before it was asked.</summary>
    public decimal? RetailPriceSdg { get; set; }
}

public enum AdjustmentReason
{
    CountDifference = 1,
    Damaged = 2,
    Expired = 3,
    Lost = 4,
    SampleOrGift = 5,
    Other = 9,
}

public enum AdjustmentStatus
{
    Pending = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>A stock correction. Requesting changes nothing; stock changes only when a manager approves (plan 06 I13).</summary>
public class StockAdjustment : AuditableEntity
{
    public const int NoteMaxLength = 500;

    public required string Number { get; set; }
    public AdjustmentReason Reason { get; set; }
    public AdjustmentStatus Status { get; set; } = AdjustmentStatus.Pending;
    public string? Notes { get; set; }

    public long? RequestedByUserId { get; set; }
    public DateTime RequestedAtUtc { get; set; }
    public long? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    public Guid RequestId { get; set; }

    public ICollection<StockAdjustmentLine> Lines { get; set; } = [];
}

public class StockAdjustmentLine : AuditableEntity
{
    public long StockAdjustmentId { get; set; }
    public int LineNo { get; set; }
    public long BatchId { get; set; }
    public long ProductId { get; set; }

    /// <summary>Positive = found / added, negative = removed.</summary>
    public int QuantityChange { get; set; }
}
