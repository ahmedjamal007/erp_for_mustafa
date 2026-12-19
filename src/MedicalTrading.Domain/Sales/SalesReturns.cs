using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Sales;

/// <summary>
/// A return of goods from a confirmed sales invoice (plan 14, R24). The invoice itself never changes; each return is its own record,
/// linked to it, with the date, the user and an optional reason. Prices and the exchange rate are the invoice's, never today's.
/// The value first lowers what is still unpaid on the invoice (<see cref="DebtReducedSdg"/>); the rest is paid back in cash from the
/// SDG cash box (<see cref="RefundSdg"/>).
/// </summary>
public class SalesReturn : AuditableEntity
{
    public const int ReturnNoMaxLength = 30;
    public const int ReasonMaxLength = 300;

    public required string ReturnNo { get; set; }
    public long SalesInvoiceId { get; set; }
    public long CustomerId { get; set; }
    public DateTime ReturnedAtUtc { get; set; }
    public long UserId { get; set; }
    public string? Reason { get; set; }

    /// <summary>The invoice's rate (SDG per USD).</summary>
    public decimal ExchangeRate { get; set; }
    public decimal ValueSdg { get; set; }
    public decimal ValueUsd { get; set; }
    public decimal DebtReducedSdg { get; set; }
    public decimal RefundSdg { get; set; }

    /// <summary>Sent by the screen; the same request saves only once (double click, retry).</summary>
    public Guid RequestId { get; set; }

    public int PrintCount { get; set; }

    public List<SalesReturnLine> Lines { get; set; } = [];
}

/// <summary>What came back from one invoice line: paid pieces and bonus pieces, into the batch the line was sold from.</summary>
public class SalesReturnLine : Entity
{
    public long SalesReturnId { get; set; }
    public int LineNo { get; set; }
    public long SalesInvoiceLineId { get; set; }
    public long ProductId { get; set; }
    public long BatchId { get; set; }
    public int Quantity { get; set; }
    public int BonusQuantity { get; set; }

    /// <summary>The invoice line's unit price.</summary>
    public decimal UnitPriceSdg { get; set; }

    /// <summary>Quantity × price less this line's share of the invoice discount (bonus pieces are worth 0).</summary>
    public decimal ValueSdg { get; set; }

    /// <summary>The cost the pieces left the batch at (from the invoice line); they come back at the same cost.</summary>
    public decimal UnitCostSdg { get; set; }
}
