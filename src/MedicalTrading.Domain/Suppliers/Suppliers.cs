using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Treasury;

namespace MedicalTrading.Domain.Suppliers;

/// <summary>A supplier (plan 11 P2). Never deleted once it has a document; deactivated instead.</summary>
public class Supplier : AuditableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int ContactMaxLength = 150;
    public const int AddressMaxLength = 300;
    public const int NotesMaxLength = 500;
    public const int MaxPaymentTermsDays = 3650;

    /// <summary>Numbered automatically, e.g. S000012.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Phone { get; set; }

    /// <summary>The phone in one comparable form (unique index), like customers' mobiles.</summary>
    [NotAudited]
    public string? PhoneKey { get; set; }

    public string? ContactPerson { get; set; }
    public string? Address { get; set; }

    /// <summary>Suggested currency of new invoices; each invoice keeps its own.</summary>
    public Currency DefaultCurrency { get; set; } = Currency.Sdg;

    /// <summary>Days from the invoice date to its due date (0 = due on the invoice date).</summary>
    public int PaymentTermsDays { get; set; }

    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// What we owe the supplier, in SDG: Σ credit − Σ debit of the supplier ledger (plan 11 A1). Changed only together with a
    /// ledger row. A negative balance is money the supplier holds for us (an advance / credit).
    /// </summary>
    [NotAudited]
    public decimal BalanceSdg { get; set; }

    public static string FormatCode(long number) => "S" + number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Supplier settings (one row): the due-date reminder (plan 11 §7).</summary>
public class SupplierSettings : AuditableEntity
{
    public const long SingletonId = 1;
    public const int DefaultDueReminderDays = 3;
    public const int MaxDueReminderDays = 365;

    /// <summary>Remind this many days before an invoice is due (overdue invoices are always included).</summary>
    public int DueReminderDays { get; set; } = DefaultDueReminderDays;
}

public enum SupplierEntryType
{
    Invoice = 1,
    /// <summary>A posted invoice was edited: the difference.</summary>
    InvoiceChanged = 2,
    InvoiceCancelled = 3,
    Payment = 4,
    /// <summary>One of our cheques bounced: the debt comes back.</summary>
    ChequeBounced = 5,
    Return = 6,
}

/// <summary>
/// One change of what we owe a supplier. Append-only. <see cref="CreditSdg"/> = we owe more (invoice);
/// <see cref="DebitSdg"/> = we owe less (payment, return, cancellation).
/// </summary>
public class SupplierLedgerEntry : Entity
{
    public const int DocumentNumberMaxLength = 30;
    public const int DescriptionMaxLength = 300;

    public long SupplierId { get; set; }
    public SupplierEntryType EntryType { get; set; }
    public long SourceId { get; set; }
    public required string DocumentNumber { get; set; }
    public DateTime EntryDateUtc { get; set; }

    public decimal DebitSdg { get; set; }
    public decimal CreditSdg { get; set; }

    /// <summary>The document's own USD value and the rate it used.</summary>
    public decimal UsdAmount { get; set; }
    public decimal ExchangeRate { get; set; }

    public string? Description { get; set; }
    public decimal BalanceAfterSdg { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public long? CreatedByUserId { get; set; }
}

public enum PurchaseInvoiceStatus
{
    Posted = 1,
    Cancelled = 2,
}

/// <summary>
/// A supplier's invoice (plan 11 §4): posted when saved (stock in, supplier balance up). Editable or cancellable only while none
/// of its pieces has left its batches (A5).
/// </summary>
public class PurchaseInvoice : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int SupplierInvoiceNoMaxLength = 50;
    public const int NotesMaxLength = 500;

    /// <summary>Our number, PUR-2026-000001 (yearly).</summary>
    public required string InvoiceNo { get; set; }
    public long SupplierId { get; set; }
    public required string SupplierInvoiceNo { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public DateOnly DueDate { get; set; }
    public Currency Currency { get; set; }

    /// <summary>SDG per USD on the invoice date (1 for SDG invoices is not used: SDG amounts need no rate).</summary>
    public decimal ExchangeRate { get; set; }

    /// <summary>Amounts in the invoice currency.</summary>
    public decimal Subtotal { get; set; }
    public Sales.DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Total { get; set; }

    /// <summary>What the invoice weighs on the supplier balance (SDG at the invoice rate).</summary>
    public decimal TotalSdg { get; set; }

    /// <summary>Settled so far, in the invoice currency (payments allocated to it).</summary>
    [NotAudited]
    public decimal Paid { get; set; }

    public PurchaseInvoiceStatus Status { get; set; } = PurchaseInvoiceStatus.Posted;
    public string? Notes { get; set; }

    /// <summary>Generated by the client once per form: a repeated save returns the first invoice.</summary>
    public Guid RequestId { get; set; }

    public List<PurchaseInvoiceLine> Lines { get; set; } = [];

    public decimal Remaining => Status == PurchaseInvoiceStatus.Cancelled ? 0 : Math.Max(0, Total - Paid);
}

public class PurchaseInvoiceLine : Entity
{
    public long PurchaseInvoiceId { get; set; }
    public int LineNo { get; set; }
    public long ProductId { get; set; }
    public long BatchId { get; set; }
    public string BatchNo { get; set; } = "";

    /// <summary>Stored like batches: <c>StockBatch.NoExpiry</c> when the product has no expiry date.</summary>
    public DateOnly ExpiryDate { get; set; }

    public int Quantity { get; set; }
    public int BonusQuantity { get; set; }

    /// <summary>In the invoice currency.</summary>
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>Cost of one paid piece in SDG, after the invoice discount (A6: bonus pieces cost 0).</summary>
    public decimal UnitCostSdg { get; set; }

    /// <summary>The selling price typed on this line (A7), applied to the product when saved; null = unchanged.</summary>
    public decimal? NewRetailPriceSdg { get; set; }
}

/// <summary>A scan / PDF of the supplier's paper invoice (A15), stored in the database so it is in the backup.</summary>
public class PurchaseAttachment : Entity
{
    public const int FileNameMaxLength = 200;
    public const int ContentTypeMaxLength = 100;
    public const int MaxBytes = 10 * 1024 * 1024;

    public long PurchaseInvoiceId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public int SizeBytes { get; set; }
    public byte[] Content { get; set; } = [];
    public DateTime UploadedAtUtc { get; set; }
    public long? UploadedByUserId { get; set; }
}

/// <summary>
/// Money paid to a supplier (plan 11 §5): cash, transfers and our own cheques. Its value settles the chosen invoices, then the
/// oldest; what is left stays as credit (<see cref="UnallocatedSdg"/>) and settles the next invoices automatically.
/// </summary>
public class SupplierPayment : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int NotesMaxLength = 500;

    /// <summary>SPAY-2026-000001 (yearly).</summary>
    public required string PaymentNo { get; set; }
    public long SupplierId { get; set; }
    public DateOnly PaymentDate { get; set; }

    /// <summary>SDG per USD on the payment date (0 when no USD is involved and no rate exists).</summary>
    public decimal ExchangeRate { get; set; }

    /// <summary>What was really paid, in SDG at the payment rate.</summary>
    public decimal ValueSdg { get; set; }

    /// <summary>What the payment took off the supplier balance (the ledger debit, still in force after bounced cheques).</summary>
    [NotAudited]
    public decimal LedgerSdg { get; set; }

    /// <summary>Part of <see cref="LedgerSdg"/> not yet settling an invoice (supplier credit).</summary>
    [NotAudited]
    public decimal UnallocatedSdg { get; set; }

    /// <summary>Set when the payment was made together with an invoice (paid at once).</summary>
    public long? PurchaseInvoiceId { get; set; }

    public string? Notes { get; set; }
    public Guid RequestId { get; set; }

    [NotAudited]
    public int PrintCount { get; set; }

    public List<SupplierPaymentPart> Parts { get; set; } = [];
    public List<SupplierPaymentAllocation> Allocations { get; set; } = [];
}

public class SupplierPaymentPart : Entity
{
    public const int ReferenceMaxLength = 50;
    public const int NotesMaxLength = 300;

    public long SupplierPaymentId { get; set; }
    public int LineNo { get; set; }
    public Sales.PaymentMethod Method { get; set; }
    public Currency Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal AmountSdg { get; set; }

    /// <summary>Transfer: the account paid from. Cheque: the account the cheque is drawn on.</summary>
    public long? BankAccountId { get; set; }
    public string? ChequeNo { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public string? TransactionNo { get; set; }
    public string? Notes { get; set; }
    public long? OutgoingChequeId { get; set; }
}

/// <summary>How much of a payment settles one invoice. Reduced when a cheque of the payment bounces or the invoice is cancelled.</summary>
public class SupplierPaymentAllocation : Entity
{
    public long SupplierPaymentId { get; set; }
    public long PurchaseInvoiceId { get; set; }

    /// <summary>In the invoice currency.</summary>
    public decimal Amount { get; set; }

    /// <summary>The same amount as it weighs on the supplier balance (SDG at the invoice rate).</summary>
    public decimal LedgerSdg { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>A cheque we gave a supplier (plan 11 A8): Pending until the bank pays it; the bank balance changes when it clears.</summary>
public class OutgoingCheque : AuditableEntity
{
    public const int ChequeNoMaxLength = 50;
    public const int NotesMaxLength = 300;

    public long BankAccountId { get; set; }
    public required string ChequeNo { get; set; }
    public Currency Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal AmountSdg { get; set; }
    public DateOnly ChequeDate { get; set; }
    public long SupplierId { get; set; }
    public long SupplierPaymentId { get; set; }
    public ChequeStatus Status { get; set; } = ChequeStatus.Pending;
    public DateTime IssuedAtUtc { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public long? DecidedByUserId { get; set; }
    public string? Notes { get; set; }
}
