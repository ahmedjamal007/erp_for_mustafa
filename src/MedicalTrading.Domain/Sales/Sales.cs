using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Treasury;

namespace MedicalTrading.Domain.Sales;

public enum PaymentMethod
{
    Cash = 1,
    BankTransfer = 2,
    Cheque = 3,
}

public enum DiscountType
{
    None = 0,
    Amount = 1,
    Percent = 2,
}

/// <summary>
/// An invoice being prepared at the point of sale (plan 10 §3). Saved on the server every few seconds; no stock, money or
/// debt effect. Not audited (it changes constantly); the confirmed invoice is. Visible to its owner (and administrators).
/// </summary>
public class PosDraft : Entity
{
    public const int NotesMaxLength = 500;

    public long OwnerUserId { get; set; }
    public long? CustomerId { get; set; }
    public DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public string? Notes { get; set; }

    /// <summary>Set when confirmed: a repeated Confirm returns this invoice (exactly once).</summary>
    public long? ConfirmedInvoiceId { get; set; }

    /// <summary>
    /// Set by "Save invoice" (plan 13): the draft leaves its owner's tabs and waits in "Pending invoices", where any POS user may take it
    /// back, confirm or delete it. Still a draft: no stock, money, debt or report effect.
    /// </summary>
    public DateTime? PendingAtUtc { get; set; }
    public long? PendingByUserId { get; set; }
    public bool IsPending => PendingAtUtc is not null;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Incremented on every save; the client sends back the version it loaded.</summary>
    public int Version { get; set; }

    public List<PosDraftLine> Lines { get; set; } = [];
    public List<PosDraftPayment> Payments { get; set; } = [];
}

public class PosDraftLine : Entity
{
    public long PosDraftId { get; set; }
    public int LineNo { get; set; }
    public long ProductId { get; set; }

    /// <summary>The batch chosen by the cashier; null = automatic (earliest expiry not yet expired).</summary>
    public long? BatchId { get; set; }

    public int Quantity { get; set; }
    public int BonusQuantity { get; set; }

    /// <summary>Only used when <see cref="PriceOverridden"/>; otherwise the product's current price applies (plan 10 S5).</summary>
    public decimal UnitPriceSdg { get; set; }

    public bool PriceOverridden { get; set; }
}

public class PosDraftPayment : Entity
{
    public const int ReferenceMaxLength = 50;
    public const int NotesMaxLength = 300;

    public long PosDraftId { get; set; }
    public int LineNo { get; set; }
    public PaymentMethod Method { get; set; }
    public Currency Currency { get; set; }
    public decimal Amount { get; set; }

    /// <summary>Bank transfer: the receiving company account. Cheque: the deposit account (R7b).</summary>
    public long? BankAccountId { get; set; }

    /// <summary>Cheque: the customer's bank.</summary>
    public long? BankId { get; set; }

    public string? ChequeNo { get; set; }
    public string? TransactionNo { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public string? Notes { get; set; }
}

/// <summary>A confirmed sales invoice (plan 10 §3). Never changed after confirmation (returns are separate documents).</summary>
public class SalesInvoice : AuditableEntity
{
    public const int InvoiceNoMaxLength = 30;
    public const int WordsMaxLength = 500;
    public const int NotesMaxLength = 500;

    public required string InvoiceNo { get; set; }
    public long DraftId { get; set; }
    public DateTime ConfirmedAtUtc { get; set; }
    public long CustomerId { get; set; }
    public long CashierUserId { get; set; }
    public decimal ExchangeRate { get; set; }
    public decimal SubtotalSdg { get; set; }
    public DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public decimal DiscountSdg { get; set; }
    public decimal NetSdg { get; set; }
    public decimal NetUsd { get; set; }

    /// <summary>What counts toward the total (all payments minus the change), at most the net.</summary>
    public decimal PaidSdg { get; set; }
    public decimal PaidUsd { get; set; }
    public decimal RemainingSdg { get; set; }
    public decimal RemainingUsd { get; set; }

    /// <summary>Cash given back to the customer (plan 10 P2).</summary>
    public decimal ChangeSdg { get; set; }

    public required string AmountInWords { get; set; }
    public string? Notes { get; set; }

    /// <summary>The customer's balance before and after this invoice (printed on the invoice).</summary>
    public decimal CustomerBalanceBeforeSdg { get; set; }
    public decimal CustomerBalanceAfterSdg { get; set; }

    [NotAudited]
    public int PrintCount { get; set; }

    public List<SalesInvoiceLine> Lines { get; set; } = [];
    public List<SalesInvoicePayment> Payments { get; set; } = [];
}

/// <summary>One line per batch sold (a draft line can be split across batches).</summary>
public class SalesInvoiceLine : Entity
{
    public long SalesInvoiceId { get; set; }
    public int LineNo { get; set; }
    public long ProductId { get; set; }
    public required string ProductCode { get; set; }
    public required string ProductNameAr { get; set; }
    public string? ProductNameEn { get; set; }
    public long BatchId { get; set; }
    public string BatchNo { get; set; } = "";
    public DateOnly? ExpiryDate { get; set; }
    public int Quantity { get; set; }
    public int BonusQuantity { get; set; }
    public decimal UnitPriceSdg { get; set; }

    /// <summary>The product's retail price at the time (differs from <see cref="UnitPriceSdg"/> when the price was changed).</summary>
    public decimal ListPriceSdg { get; set; }

    public decimal LineTotalSdg { get; set; }

    /// <summary>Cost of the batch sold, per piece (profit, plan 06 I17).</summary>
    public decimal UnitCostSdg { get; set; }
}

public class SalesInvoicePayment : Entity
{
    public long SalesInvoiceId { get; set; }
    public int LineNo { get; set; }
    public PaymentMethod Method { get; set; }
    public Currency Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal ExchangeRate { get; set; }
    public decimal AmountSdg { get; set; }
    public decimal AmountUsd { get; set; }
    public long? BankAccountId { get; set; }
    public long? BankId { get; set; }
    public long? IncomingChequeId { get; set; }
    public string? ChequeNo { get; set; }
    public string? TransactionNo { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public string? Notes { get; set; }
}
