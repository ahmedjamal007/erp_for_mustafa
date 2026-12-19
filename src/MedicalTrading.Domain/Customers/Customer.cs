using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Customers;

/// <summary>A customer (plan 09 §2): one name and an optional, unique mobile. Never deleted once it has a transaction.</summary>
public class Customer : AuditableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int AddressMaxLength = 300;
    public const int NotesMaxLength = 500;

    /// <summary>Numbered automatically, e.g. C000123.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>As typed. Unique among customers (plan 09 C2, changed 2026-12-16), compared through <see cref="MobileKey"/>.</summary>
    public string? Mobile { get; set; }

    /// <summary>
    /// The mobile reduced to one comparable form (<see cref="MobileKeyOf"/>), with a unique index: 0912 345 678,
    /// 0912-345678 and +249 912 345 678 are the same number.
    /// </summary>
    [NotAudited]
    public string? MobileKey { get; set; }
    public string? Phone2 { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// The built-in "عميل نقدي" for walk-in sales (plan 10 C8): created at start-up, cannot be deleted or deactivated,
    /// and its invoices must be fully paid.
    /// </summary>
    public bool IsCashCustomer { get; set; }

    /// <summary>
    /// Σ debit − Σ credit of the customer's ledger, in SDG (plan 09 §3). Changed only together with a ledger row, so the
    /// ledger is its audit trail. The USD balance is never stored: it is this ÷ today's rate (Q1).
    /// </summary>
    [NotAudited]
    public decimal BalanceSdg { get; set; }

    /// <summary>Digits only (Arabic-Indic digits too); the international prefix +249 / 00249 becomes the local 0.</summary>
    public static string? MobileKeyOf(string? mobile)
    {
        if (string.IsNullOrWhiteSpace(mobile)) return null;
        var digits = new string([.. mobile.Where(char.IsDigit).Select(c => (char)('0' + (int)char.GetNumericValue(c)))]);
        if (digits.StartsWith("00", StringComparison.Ordinal)) digits = digits[2..];
        if (digits.StartsWith("249", StringComparison.Ordinal) && digits.Length == 12) digits = "0" + digits[3..];
        return digits.Length == 0 ? null : digits;
    }

    public static string FormatCode(long number) => "C" + number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Customer settings (one row). Plan 09 §8: the overdue debt alert.</summary>
public class CustomerSettings : AuditableEntity
{
    public const long SingletonId = 1;
    public const int DefaultDebtAlertDays = 30;
    public const int MaxDebtAlertDays = 3650;

    /// <summary>A customer is overdue when the oldest unpaid debt is older than this many days; 0 = alert off (D3).</summary>
    public int DebtAlertDays { get; set; } = DefaultDebtAlertDays;
}

public enum CustomerEntryType
{
    Invoice = 1,
    InvoicePayment = 2,
    DebtPayment = 3,
    ChequeCleared = 4,
    /// <summary>A sales return (plan 14): a credit for its whole value, tied to the invoice it came from.</summary>
    Return = 5,
    /// <summary>The part of a return paid back in cash: a debit, so only the debt part moves the balance.</summary>
    Refund = 6,
}

/// <summary>
/// One change of a customer's balance (plan 04 §1). Append-only: never updated or deleted; one row per source document
/// (unique entry type + source id), so a document posts only once.
/// </summary>
public class CustomerLedgerEntry : Entity
{
    public const int DocumentNumberMaxLength = 30;
    public const int DescriptionMaxLength = 300;

    public long CustomerId { get; set; }
    public CustomerEntryType EntryType { get; set; }
    public long SourceId { get; set; }
    public required string DocumentNumber { get; set; }

    /// <summary>The business date-time of the document (orders the statement and sets its period).</summary>
    public DateTime EntryDateUtc { get; set; }

    public decimal DebitSdg { get; set; }
    public decimal CreditSdg { get; set; }

    /// <summary>The document's own USD value and the rate it used (shown on the statement).</summary>
    public decimal UsdAmount { get; set; }
    public decimal ExchangeRate { get; set; }

    public string? Description { get; set; }

    /// <summary>The customer's balance after this entry.</summary>
    public decimal BalanceAfterSdg { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public long? CreatedByUserId { get; set; }
}

/// <summary>
/// A debt payment (سداد مديونية, plan 11 §5b / plan 04 §3): cash and transfers lower the balance at once, cheques when they clear.
/// Printed as a receipt (سند قبض).
/// </summary>
public class CustomerPayment : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int NotesMaxLength = 500;
    public const int WordsMaxLength = 500;

    /// <summary>RCP-2026-000001 (yearly).</summary>
    public required string PaymentNo { get; set; }
    public long CustomerId { get; set; }
    public DateTime PaidAtUtc { get; set; }
    public decimal ExchangeRate { get; set; }

    /// <summary>All parts in SDG (cheques included).</summary>
    public decimal AmountSdg { get; set; }
    public decimal AmountUsd { get; set; }

    /// <summary>Cash and transfers: what lowered the balance now.</summary>
    public decimal CreditedSdg { get; set; }

    public decimal BalanceBeforeSdg { get; set; }
    public decimal BalanceAfterSdg { get; set; }
    public required string AmountInWords { get; set; }
    public string? Notes { get; set; }
    public Guid RequestId { get; set; }

    [NotAudited]
    public int PrintCount { get; set; }

    public List<CustomerPaymentPart> Parts { get; set; } = [];
}

public class CustomerPaymentPart : Entity
{
    public const int ReferenceMaxLength = 50;
    public const int NotesMaxLength = 300;

    public long CustomerPaymentId { get; set; }
    public int LineNo { get; set; }
    public Sales.PaymentMethod Method { get; set; }
    public Treasury.Currency Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal AmountSdg { get; set; }
    public decimal AmountUsd { get; set; }

    /// <summary>Transfer: the receiving company account. Cheque: the deposit account.</summary>
    public long? BankAccountId { get; set; }
    public long? BankId { get; set; }
    public string? ChequeNo { get; set; }
    public string? TransactionNo { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public string? Notes { get; set; }
    public long? IncomingChequeId { get; set; }
}
