using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Treasury;

public enum Currency
{
    Sdg = 1,
    Usd = 2,
}

/// <summary>
/// A cash box (plan 10 §2): the SDG box and, since plan 12 §3b, the USD box. Both rows are created at start-up; a balance changes only
/// with a movement, in the box's own currency.
/// </summary>
public class CashBox : AuditableEntity
{
    /// <summary>The SDG cash box (الخزينة الرئيسية).</summary>
    public const long MainId = 1;
    /// <summary>The USD cash box (خزينة الدولار).</summary>
    public const long UsdId = 2;
    public const int NameMaxLength = 100;

    public required string Name { get; set; }
    public Currency Currency { get; set; } = Currency.Sdg;

    /// <summary>In <see cref="Currency"/>.</summary>
    [NotAudited]
    public decimal Balance { get; set; }

    /// <summary>The box that holds this currency.</summary>
    public static long For(Currency currency) => currency == Currency.Usd ? UsdId : MainId;
}

/// <summary>A company bank account (R2). Balance in the account's own currency, changed only with a movement.</summary>
public class BankAccount : AuditableEntity
{
    public const int BankNameMaxLength = 150;
    public const int HolderMaxLength = 150;
    public const int NumberMaxLength = 50;
    public const int BranchMaxLength = 100;
    public const int NotesMaxLength = 500;

    public required string BankName { get; set; }
    public required string AccountHolder { get; set; }
    public required string AccountNumber { get; set; }
    public string? Branch { get; set; }
    public Currency Currency { get; set; }
    public decimal OpeningBalance { get; set; }

    [NotAudited]
    public decimal Balance { get; set; }

    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }

    public string Display => $"{BankName} - {AccountNumber} ({(Currency == Currency.Usd ? "USD" : "SDG")})";
}

/// <summary>A cheque-issuing bank (the customer's bank), chosen on cheque payments. Not a company account.</summary>
public class Bank : AuditableEntity
{
    public const int NameMaxLength = 150;

    public required string NameAr { get; set; }
    public string? NameEn { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum TreasuryAccountKind
{
    CashBox = 1,
    BankAccount = 2,
}

public enum TreasuryMovementType
{
    OpeningBalance = 1,
    SaleCash = 10,
    SaleTransfer = 11,
    /// <summary>Cash paid back to a customer for a sales return (plan 14).</summary>
    SaleReturnRefund = 12,
    SupplierCash = 20,
    SupplierTransfer = 21,
    OutgoingChequeCleared = 22,
    CustomerPaymentCash = 30,
    CustomerPaymentTransfer = 31,
    IncomingChequeCleared = 32,
}

/// <summary>
/// One change of a cash box or bank account balance. Append-only; one row per document per account
/// (unique type + source + account), written in the document's transaction under a row lock on the account.
/// </summary>
public class TreasuryMovement : Entity
{
    public const int DocumentNumberMaxLength = 30;
    public const int DescriptionMaxLength = 300;

    public TreasuryAccountKind AccountKind { get; set; }
    public long AccountId { get; set; }
    public TreasuryMovementType Type { get; set; }
    public long SourceId { get; set; }
    public required string DocumentNumber { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Currency Currency { get; set; }

    /// <summary>Positive = money in, negative = money out.</summary>
    public decimal Amount { get; set; }

    public decimal BalanceAfter { get; set; }
    public string? Description { get; set; }
    public long? UserId { get; set; }
}

public enum ChequeStatus
{
    Pending = 1,
    Cleared = 2,
    Bounced = 3,
}

/// <summary>
/// A cheque received from a customer (R7 / R7b, plan 04 §2). Created only when an invoice is confirmed (later also by a debt
/// payment), as Pending: no balance changes until it is cleared (Treasury step). Unique per bank + cheque number.
/// </summary>
public class IncomingCheque : AuditableEntity
{
    public const int ChequeNoMaxLength = 50;
    public const int TransactionNoMaxLength = 50;
    public const int NotesMaxLength = 500;

    public long BankId { get; set; }
    public required string ChequeNo { get; set; }
    public required string TransactionNo { get; set; }
    public Currency Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal ExchangeRate { get; set; }
    public decimal AmountSdg { get; set; }
    public decimal AmountUsd { get; set; }
    public DateOnly ChequeDate { get; set; }
    public long CustomerId { get; set; }
    public long? SalesInvoiceId { get; set; }
    public long? SalesInvoicePaymentId { get; set; }

    /// <summary>Set when the cheque came with a debt payment (سداد) instead of an invoice.</summary>
    public long? CustomerPaymentId { get; set; }

    /// <summary>Company account that will receive the money (R7b); required to clear.</summary>
    public long? DepositBankAccountId { get; set; }

    public ChequeStatus Status { get; set; } = ChequeStatus.Pending;
    public DateTime ReceivedAtUtc { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public long? DecidedByUserId { get; set; }
    public string? Notes { get; set; }
}
