using MedicalTrading.Contracts.Common;

namespace MedicalTrading.Contracts.Treasury;

public enum CurrencyDto { Sdg = 1, Usd = 2 }

public enum TreasuryMovementTypeDto { OpeningBalance = 1, SaleCash = 10, SaleTransfer = 11 }

public enum ChequeStatusDto { Pending = 1, Cleared = 2, Bounced = 3 }

public record CashBoxDto(long Id, string Name, decimal BalanceSdg);

/// <param name="Amount">Positive = in, negative = out, in the account's currency.</param>
public record TreasuryMovementDto(long Id, DateTime OccurredAtUtc, TreasuryMovementTypeDto Type, string DocumentNumber, string? Description,
    CurrencyDto Currency, decimal Amount, decimal BalanceAfter, string? UserName);

public record TreasuryMovementQuery : PagedRequest
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <param name="HasMovements">True once money moved (besides the opening balance): currency and opening balance are then fixed.</param>
public record BankAccountDto(long Id, string BankName, string AccountHolder, string AccountNumber, string? Branch, CurrencyDto Currency,
    decimal OpeningBalance, decimal Balance, bool IsActive, string? Notes, bool HasMovements, int Version)
{
    public string Display => $"{BankName} - {AccountNumber} ({(Currency == CurrencyDto.Usd ? "USD" : "SDG")})";
}

public record SaveBankAccountRequest(string BankName, string AccountHolder, string AccountNumber, string? Branch, CurrencyDto Currency,
    decimal OpeningBalance, bool IsActive, string? Notes, int Version);

public record BankDto(long Id, string NameAr, string? NameEn, bool IsActive, int Version);

public record SaveBankRequest(string NameAr, string? NameEn, bool IsActive, int Version);

public record IncomingChequeDto(long Id, long BankId, string BankName, string ChequeNo, string TransactionNo, CurrencyDto Currency, decimal Amount,
    decimal AmountSdg, decimal AmountUsd, DateOnly ChequeDate, long CustomerId, string CustomerCode, string CustomerName, long? InvoiceId,
    string? InvoiceNo, string? DepositAccount, ChequeStatusDto Status, DateTime ReceivedAtUtc, string? Notes);

/// <summary>Search: cheque no., transaction no., customer, invoice no.; filters by status, bank and cheque date (inclusive).</summary>
public record ChequeQuery : PagedRequest
{
    public ChequeStatusDto? Status { get; init; }
    public long? BankId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}
