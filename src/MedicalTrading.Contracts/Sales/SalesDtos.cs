using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.Contracts.Sales;

public enum PaymentMethodDto { Cash = 1, BankTransfer = 2, Cheque = 3 }

public enum DiscountTypeDto { None = 0, Amount = 1, Percent = 2 }

// ------------------------------------------------------------------ options and products

public record PosBankAccountDto(long Id, string Display, CurrencyDto Currency);

public record PosBankDto(long Id, string Name);

/// <param name="Rate">Today's SDG per USD; null when none was ever entered (confirmation is then refused).</param>
/// <param name="MaxDiscountPercent">The user's limit (highest of their roles; administrators 100). 0 = no discount.</param>
/// <param name="DefaultDepositAccountId">The most recently added active bank account (R7b).</param>
public record PosOptionsDto(
    IReadOnlyList<PosBankAccountDto> BankAccounts, IReadOnlyList<PosBankDto> Banks, long? DefaultDepositAccountId, decimal? Rate,
    decimal MaxDiscountPercent, bool CanChangePrice, bool CanGiveBonus, CustomerLookupDto CashCustomer);

/// <summary>A product as the cashier sees it (no buying price).</summary>
/// <param name="AvailableQty">Sellable pieces: batches with stock that are not expired.</param>
/// <param name="ExpiredQty">Pieces in expired batches (sold only when the cashier picks that batch).</param>
public record PosProductDto(long Id, string Code, string? Barcode, string NameAr, string? NameEn, decimal RetailPriceSdg, int AvailableQty, bool HasExpiry,
    int ExpiredQty = 0);

public record PosBatchDto(long Id, string BatchNo, DateOnly? ExpiryDate, int QuantityOnHand, ExpiryStateDto ExpiryState);

// ------------------------------------------------------------------ drafts

/// <param name="BatchId">Null = automatic: earliest expiry not yet expired (plan 10 B1).</param>
/// <param name="UnitPriceSdg">Used only when <paramref name="PriceOverridden"/>; otherwise the product's current price applies.</param>
public record DraftLineInput(long ProductId, long? BatchId, int Quantity, int BonusQuantity, decimal UnitPriceSdg, bool PriceOverridden);

/// <param name="BankAccountId">Bank transfer: the receiving account. Cheque: the deposit account (R7b).</param>
/// <param name="BankId">Cheque: the customer's bank.</param>
public record DraftPaymentInput(PaymentMethodDto Method, CurrencyDto Currency, decimal Amount, long? BankAccountId, long? BankId, string? ChequeNo,
    string? TransactionNo, DateOnly? ChequeDate, string? Notes);

public record SaveDraftRequest(long? CustomerId, DiscountTypeDto DiscountType, decimal DiscountValue, string? Notes,
    IReadOnlyList<DraftLineInput> Lines, IReadOnlyList<DraftPaymentInput> Payments, int Version);

/// <summary>Pieces taken from one batch (a line can use several, plan 10 B1).</summary>
public record BatchUseDto(long BatchId, string BatchNo, DateOnly? ExpiryDate, int Pieces, bool Expired);

/// <param name="Allocation">Batches the line would use if confirmed now.</param>
/// <param name="Shortage">Pieces (quantity + bonus) that are not in stock.</param>
public record DraftLineDto(int LineNo, long ProductId, string ProductCode, string ProductNameAr, string? ProductNameEn, decimal ListPriceSdg,
    decimal UnitPriceSdg, bool PriceOverridden, int Quantity, int BonusQuantity, long? BatchId, decimal LineTotalSdg, int AvailableQty,
    IReadOnlyList<BatchUseDto> Allocation, int Shortage, int ExpiredQty = 0);

public enum DraftWarningKind { BelowCost = 1, ExpiredBatch = 2, NotEnoughStock = 3, OverdueCustomer = 4, DiscountTooHigh = 5, NoRate = 6, Other = 9 }

/// <param name="Blocking">True when confirmation will be refused until it is fixed.</param>
/// <param name="Code">Text key for the desktop ("Pos.Warn.{Code}", formatted with <paramref name="Args"/>); <paramref name="Message"/> is the English fallback.</param>
public record DraftWarningDto(DraftWarningKind Kind, int? LineNo, string Message, bool Blocking, string Code = "", IReadOnlyList<string>? Args = null);

/// <summary>
/// Warning codes that only mean "something is not filled in yet" (plan 12 §1). Clients show them after the user presses Confirm,
/// not while the invoice is being typed; every other warning (stock, expiry, overdue, below cost, discount, rate) is shown at once.
/// </summary>
public static class DraftWarningCodes
{
    public const string NoCustomer = "NoCustomer";
    public const string NoLines = "NoLines";

    /// <summary>Payment warnings: <c>Args[0]</c> is the payment's number (1 = first payment row).</summary>
    public static readonly IReadOnlySet<string> PaymentInput = new HashSet<string>(StringComparer.Ordinal)
    {
        "PaymentAmount", "TransferAccount", "TransferCurrency", "TransferReference", "ChequeBank", "ChequeDetails", "DepositAccount",
        "ChequeTwice", "ChequeExists",
    };

    public static bool IsInput(string? code) => code is NoCustomer or NoLines || (code is not null && PaymentInput.Contains(code));
}

public record DraftDto(
    long Id, long OwnerUserId, string? OwnerName, CustomerLookupDto? Customer, DiscountTypeDto DiscountType, decimal DiscountValue, string? Notes,
    IReadOnlyList<DraftLineDto> Lines, IReadOnlyList<DraftPaymentInput> Payments, SalesTotals Totals, decimal? Rate, string AmountInWords,
    IReadOnlyList<DraftWarningDto> Warnings, long? ConfirmedInvoiceId, DateTime UpdatedAtUtc, int Version);

public record DraftSummaryDto(long Id, string? CustomerName, int LineCount, decimal NetSdg, DateTime UpdatedAtUtc, string? OwnerName);

public record ConfirmDraftRequest(int Version);

/// <summary>"Save invoice" (plan 13): the draft, as saved at this version, becomes a pending invoice.</summary>
public record SavePendingRequest(int Version);

/// <summary>A pending invoice (plan 13). <paramref name="NetSdg"/> is at today's prices (lines without a typed price follow the product).</summary>
public record PendingInvoiceDto(long Id, string? CustomerName, int LineCount, decimal NetSdg, string? SavedBy, DateTime SavedAtUtc);

// ------------------------------------------------------------------ invoices

public record InvoiceLineDto(int LineNo, long ProductId, string ProductCode, string ProductNameAr, string? ProductNameEn, string BatchNo,
    DateOnly? ExpiryDate, int Quantity, int BonusQuantity, decimal UnitPriceSdg, decimal LineTotalSdg);

public record InvoicePaymentDto(int LineNo, PaymentMethodDto Method, CurrencyDto Currency, decimal Amount, decimal ExchangeRate, decimal AmountSdg,
    decimal AmountUsd, string? BankAccount, string? BankName, string? ChequeNo, string? TransactionNo, DateOnly? ChequeDate,
    ChequeStatusDto? ChequeStatus, string? Notes);

public record SalesInvoiceDto(
    long Id, string InvoiceNo, DateTime ConfirmedAtUtc, long CustomerId, string CustomerCode, string CustomerName, string? CustomerMobile,
    string? CashierName, decimal ExchangeRate, decimal SubtotalSdg, DiscountTypeDto DiscountType, decimal DiscountValue, decimal DiscountSdg,
    decimal NetSdg, decimal NetUsd, decimal PaidSdg, decimal PaidUsd, decimal RemainingSdg, decimal RemainingUsd, decimal ChangeSdg,
    string AmountInWords, string? Notes, decimal CustomerBalanceBeforeSdg, decimal CustomerBalanceAfterSdg, int PrintCount,
    IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<InvoicePaymentDto> Payments);

public record SalesInvoiceListItemDto(long Id, string InvoiceNo, DateTime ConfirmedAtUtc, string CustomerCode, string CustomerName,
    string? CashierName, decimal NetSdg, decimal PaidSdg, decimal RemainingSdg);

/// <summary>
/// Today's sales for the Sales invoices tab (R20): the invoices the user may see, confirmed today. Cash = fully paid when confirmed
/// (nothing remaining, any method); credit = something left on the customer's account. Amounts are net invoice totals.
/// </summary>
/// <param name="ReturnCount">Today's sales returns (plan 14, Q8) the user may see, and their value.</param>
public record SalesTodaySummaryDto(int Count, int CashCount, decimal CashNetSdg, int CreditCount, decimal CreditNetSdg, int ReturnCount = 0,
    decimal ReturnSdg = 0);

/// <summary>Search: invoice no., customer name / code / phone. Dates are inclusive local days.</summary>
public record SalesInvoiceQuery : PagedRequest
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public long? CustomerId { get; init; }
}

/// <summary>The company header printed on documents.</summary>
public record PrintHeaderDto(string CompanyName, string? AdditionalInfo, IReadOnlyList<string> Phones, IReadOnlyList<string> Locations, byte[]? Logo);

/// <param name="IsCopy">A reprint: the document is marked "نسخة".</param>
public record InvoicePrintDto(SalesInvoiceDto Invoice, PrintHeaderDto Header, bool IsCopy);
