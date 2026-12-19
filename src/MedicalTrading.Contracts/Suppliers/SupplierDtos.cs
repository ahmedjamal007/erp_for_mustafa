using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.Contracts.Suppliers;

// ------------------------------------------------------------------ suppliers (plan 11 P2)

/// <param name="BalanceUsd">SDG balance ÷ today's rate; null when no rate exists.</param>
/// <param name="DueSoonSdg">Unpaid part of invoices due within the reminder days (not yet overdue), in SDG.</param>
/// <param name="OverdueSdg">Unpaid part of invoices past their due date, in SDG.</param>
public record SupplierListItemDto(long Id, string Code, string Name, string? Phone, string? ContactPerson, CurrencyDto DefaultCurrency,
    int PaymentTermsDays, decimal BalanceSdg, decimal? BalanceUsd, decimal DueSoonSdg, decimal OverdueSdg, bool IsActive);

public record SupplierDto(long Id, string Code, string Name, string? Phone, string? ContactPerson, string? Address, CurrencyDto DefaultCurrency,
    int PaymentTermsDays, string? Notes, bool IsActive, decimal BalanceSdg, decimal? BalanceUsd, bool HasDocuments, int Version);

/// <param name="Version">0 for a new supplier; otherwise the version that was loaded.</param>
public record SaveSupplierRequest(string Name, string? Phone, string? ContactPerson, string? Address, CurrencyDto DefaultCurrency,
    int PaymentTermsDays, string? Notes, bool IsActive, int Version);

public record SupplierQuery : PagedRequest
{
    public bool IncludeInactive { get; init; }
    /// <summary>Only suppliers we owe (balance &gt; 0), highest first.</summary>
    public bool WithBalanceOnly { get; init; }
    /// <summary>Only suppliers with invoices due soon or overdue, most overdue first.</summary>
    public bool DueOnly { get; init; }
}

/// <summary>Autocomplete row (name, phone or code).</summary>
public record SupplierLookupDto(long Id, string Code, string Name, string? Phone, CurrencyDto DefaultCurrency, int PaymentTermsDays,
    decimal BalanceSdg, bool IsActive);

/// <param name="DueReminderDays">Remind this many days before invoices are due.</param>
public record SupplierSettingsDto(int DueReminderDays, int Version);

/// <summary>One row of the supplier import: text as read from Excel, checked by the server.</summary>
public record SupplierImportRow(int RowNumber, string? Name, string? Phone, string? ContactPerson, string? Address, string? Currency, string? PaymentTermsDays);

public record SupplierImportRequest(IReadOnlyList<SupplierImportRow> Rows, Guid RequestId);

public record SupplierImportResult(bool IsValid, int RowCount, IReadOnlyList<Inventory.ImportRowError> Errors, int Imported);

// ------------------------------------------------------------------ purchase invoices (plan 11 §4)

public enum PurchaseInvoiceStatusDto { Posted = 1, Cancelled = 2 }

/// <param name="LastCostSdg">Cost of the most recent batch received; null when never received (or the user may not see costs).</param>
public record PurchaseProductDto(long Id, string Code, string? Barcode, string NameAr, string? NameEn, bool HasExpiry, decimal RetailPriceSdg,
    decimal? LastCostSdg, int Stock);

/// <summary>The exchange rate in force on a purchase invoice's date (null = no rate set yet).</summary>
public record PurchaseRateDto(DateOnly Date, decimal? Rate);

/// <param name="UnitPrice">Price of one paid piece, in the invoice currency.</param>
/// <param name="NewRetailPriceSdg">A new selling price for the product (A7); null = unchanged.</param>
public record PurchaseLineInput(long ProductId, string? BatchNo, DateOnly? ExpiryDate, int Quantity, int BonusQuantity, decimal UnitPrice,
    decimal? NewRetailPriceSdg);

/// <summary>Money paid to a supplier: cash (SDG, from the cash box), a transfer from our account, or our own cheque.</summary>
public record SupplierPaymentPartInput(PaymentMethodDto Method, CurrencyDto Currency, decimal Amount, long? BankAccountId, string? ChequeNo,
    DateOnly? ChequeDate, string? TransactionNo, string? Notes);

/// <param name="DueDate">Null = invoice date + the supplier's payment terms.</param>
/// <param name="Payments">Paid together with the invoice (the rest stays on credit).</param>
/// <param name="Version">0 for a new invoice; otherwise the version that was loaded (editing).</param>
public record SavePurchaseInvoiceRequest(long SupplierId, string SupplierInvoiceNo, DateOnly InvoiceDate, DateOnly? DueDate, CurrencyDto Currency,
    DiscountTypeDto DiscountType, decimal DiscountValue, string? Notes, IReadOnlyList<PurchaseLineInput> Lines,
    IReadOnlyList<SupplierPaymentPartInput> Payments, Guid RequestId, int Version);

public record PurchaseInvoiceLineDto(int LineNo, long ProductId, string ProductCode, string ProductNameAr, long BatchId, string BatchNo,
    DateOnly? ExpiryDate, int Quantity, int BonusQuantity, decimal UnitPrice, decimal LineTotal, decimal UnitCostSdg, decimal? NewRetailPriceSdg,
    decimal CurrentRetailPriceSdg, bool HasExpiry);

public record PurchaseAttachmentDto(long Id, string FileName, string ContentType, int SizeBytes, DateTime UploadedAtUtc, string? UploadedBy);

/// <summary>A payment that settled (part of) the invoice.</summary>
public record InvoiceSettlementDto(long PaymentId, string PaymentNo, DateOnly PaymentDate, decimal Amount);

/// <param name="CanEdit">False once some of its pieces left their batches (sold, adjusted, returned): only a return then (A5).</param>
/// <param name="LockedReason">Why it cannot be edited (English; shown as is).</param>
public record PurchaseInvoiceDto(
    long Id, string InvoiceNo, long SupplierId, string SupplierCode, string SupplierName, string SupplierInvoiceNo, DateOnly InvoiceDate,
    DateOnly DueDate, CurrencyDto Currency, decimal ExchangeRate, decimal Subtotal, DiscountTypeDto DiscountType, decimal DiscountValue,
    decimal DiscountAmount, decimal Total, decimal TotalSdg, decimal Paid, decimal Remaining, PurchaseInvoiceStatusDto Status, string? Notes,
    DateTime CreatedAtUtc, string? CreatedBy, bool CanEdit, string? LockedReason, IReadOnlyList<PurchaseInvoiceLineDto> Lines,
    IReadOnlyList<PurchaseAttachmentDto> Attachments, IReadOnlyList<InvoiceSettlementDto> Settlements, int Version);

public record PurchaseInvoiceListItemDto(long Id, string InvoiceNo, long SupplierId, string SupplierName, string SupplierInvoiceNo,
    DateOnly InvoiceDate, DateOnly DueDate, CurrencyDto Currency, decimal Total, decimal Paid, decimal Remaining, PurchaseInvoiceStatusDto Status,
    bool IsOverdue, int AttachmentCount);

public record PurchaseInvoiceQuery : PagedRequest
{
    public long? SupplierId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public PurchaseInvoiceStatusDto? Status { get; init; }
    /// <summary>Posted invoices with something left to pay, oldest due date first.</summary>
    public bool UnpaidOnly { get; init; }
}

public record CancelPurchaseInvoiceRequest(string? Reason, int Version);

/// <summary>A scan or PDF of the supplier's invoice (PDF, JPG or PNG, at most 10 MB).</summary>
public record UploadAttachmentRequest(string FileName, string ContentType, byte[] Content);

public record AttachmentContentDto(long Id, string FileName, string ContentType, byte[] Content);

// ------------------------------------------------------------------ supplier payments (plan 11 §5, §5b)

/// <param name="Amount">In the invoice's own currency.</param>
public record AllocationInput(long PurchaseInvoiceId, decimal Amount);

/// <param name="Allocations">The invoices the user ticked (A14); what is left settles the oldest, then stays as credit.</param>
public record CreateSupplierPaymentRequest(long SupplierId, DateOnly PaymentDate, string? Notes, IReadOnlyList<SupplierPaymentPartInput> Parts,
    IReadOnlyList<AllocationInput> Allocations, Guid RequestId);

public record SupplierPaymentPartDto(int LineNo, PaymentMethodDto Method, CurrencyDto Currency, decimal Amount, decimal AmountSdg, string? Account,
    string? ChequeNo, DateOnly? ChequeDate, string? TransactionNo, ChequeStatusDto? ChequeStatus);

public record SupplierPaymentAllocationDto(long InvoiceId, string InvoiceNo, string SupplierInvoiceNo, CurrencyDto Currency, decimal Amount);

/// <param name="ValueSdg">What was paid, in SDG at the payment rate.</param>
/// <param name="LedgerSdg">What it took off the balance (invoices at their own rate); the difference is the exchange difference.</param>
/// <param name="UnallocatedSdg">Still not settling an invoice (supplier credit).</param>
public record SupplierPaymentDto(long Id, string PaymentNo, long SupplierId, string SupplierCode, string SupplierName, DateOnly PaymentDate,
    decimal ExchangeRate, decimal ValueSdg, decimal LedgerSdg, decimal UnallocatedSdg, string? Notes, DateTime CreatedAtUtc, string? CreatedBy,
    long? PurchaseInvoiceId, IReadOnlyList<SupplierPaymentPartDto> Parts, IReadOnlyList<SupplierPaymentAllocationDto> Allocations);

public record SupplierPaymentQuery : PagedRequest
{
    public long? SupplierId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

// ------------------------------------------------------------------ statement (كشف حساب مورد)

public enum SupplierEntryTypeDto { Invoice = 1, InvoiceChanged = 2, InvoiceCancelled = 3, Payment = 4, ChequeBounced = 5, Return = 6 }

/// <param name="DebitSdg">We owe less (payment, cancellation).</param>
/// <param name="CreditSdg">We owe more (invoice).</param>
/// <param name="BalanceSdg">What we owe after this line.</param>
public record SupplierStatementLineDto(DateTime EntryDateUtc, SupplierEntryTypeDto EntryType, long SourceId, string DocumentNumber, string? Description,
    decimal DebitSdg, decimal CreditSdg, decimal BalanceSdg, decimal UsdAmount, decimal ExchangeRate);

/// <param name="Invoices">The invoices shown in the period, with their lines (PDF / Excel details, A11).</param>
/// <param name="PendingChequesSdg">Our cheques still pending (already deducted from the balance).</param>
public record SupplierStatementDto(long SupplierId, string Code, string Name, string? Phone, DateOnly? From, DateOnly? To,
    decimal OpeningBalanceSdg, decimal TotalDebitSdg, decimal TotalCreditSdg, decimal ClosingBalanceSdg, decimal? TodayRate,
    decimal? ClosingBalanceUsd, IReadOnlyList<SupplierStatementLineDto> Lines, decimal BalanceSdg, decimal PendingChequesSdg,
    IReadOnlyList<PurchaseInvoiceDto> Invoices, PrintHeaderDto? Header = null);

// ------------------------------------------------------------------ printing (receipt / voucher, plan 11 P15)

public enum VoucherKindDto { CustomerReceipt = 1, SupplierPayment = 2 }

/// <summary>One payment row on the printed receipt / voucher.</summary>
public record VoucherLineDto(PaymentMethodDto Method, CurrencyDto Currency, decimal Amount, string? Details);

/// <summary>سند قبض (customer debt payment) or سند صرف (supplier payment), A5.</summary>
/// <param name="IsCopy">A reprint: marked "نسخة".</param>
public record VoucherPrintDto(VoucherKindDto Kind, string Number, DateTime DateUtc, string PartyCode, string PartyName, decimal AmountSdg,
    decimal AmountUsd, decimal ExchangeRate, string AmountInWords, IReadOnlyList<VoucherLineDto> Lines, decimal BalanceBeforeSdg,
    decimal BalanceAfterSdg, string? UserName, string? Notes, IReadOnlyList<string> Settles, PrintHeaderDto Header, bool IsCopy);

/// <summary>What the payment rows offer: our active bank accounts, the banks (customers' cheques), today's rate and the cash box.</summary>
/// <param name="CashBoxUsd">What the USD cash box holds (plan 12 §3b).</param>
public record PaymentOptionsDto(IReadOnlyList<PosBankAccountDto> BankAccounts, IReadOnlyList<PosBankDto> Banks, decimal? Rate, decimal CashBoxSdg,
    decimal CashBoxUsd);
