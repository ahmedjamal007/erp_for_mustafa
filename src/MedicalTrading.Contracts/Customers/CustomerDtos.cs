using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;

namespace MedicalTrading.Contracts.Customers;

/// <param name="BalanceUsd">The balance in USD at each open invoice's own rate (plan 12 §3; today's rate is not used).</param>
public record CustomerListItemDto(long Id, string Code, string Name, string? Mobile, decimal BalanceSdg, decimal? BalanceUsd, bool IsActive);

public record CustomerDto(
    long Id, string Code, string Name, string? Mobile, string? Phone2, string? Address, string? Notes, bool IsActive,
    decimal BalanceSdg, decimal? BalanceUsd, bool HasTransactions, int Version);

/// <param name="Version">0 for a new customer; otherwise the version that was loaded.</param>
public record SaveCustomerRequest(string Name, string? Mobile, string? Phone2, string? Address, string? Notes, bool IsActive, int Version);

public record CustomerQuery : PagedRequest
{
    public bool IncludeInactive { get; init; }
    /// <summary>Only customers who owe something (balance &gt; 0), highest balance first.</summary>
    public bool WithBalanceOnly { get; init; }
}

public enum CustomerEntryTypeDto { Invoice = 1, InvoicePayment = 2, DebtPayment = 3, ChequeCleared = 4, Return = 5, Refund = 6 }

/// <param name="SourceId">The document's id (e.g. the invoice), to open its details.</param>
public record StatementLineDto(
    DateTime EntryDateUtc, CustomerEntryTypeDto EntryType, long SourceId, string DocumentNumber, string? Description,
    decimal DebitSdg, decimal CreditSdg, decimal BalanceSdg, decimal UsdAmount, decimal ExchangeRate);

/// <summary>كشف حساب (plan 09 §4). Dates are local calendar days of the Main Computer, inclusive; null = from the start / until now.</summary>
/// <param name="TodayRate">Today's SDG per USD; null when no rate exists yet.</param>
/// <param name="ClosingBalanceUsd">The closing balance in USD at each open debt's own rate (plan 12 §3), as at the end of the period.</param>
/// <param name="BalanceUsd">Today's balance in USD at each open debt's own rate.</param>
/// <param name="Overdue">Null when the customer is not overdue (or the alert is off). Always for today, whatever the period.</param>
public record CustomerStatementDto(
    long CustomerId, string Code, string Name, string? Mobile, DateOnly? From, DateOnly? To,
    decimal OpeningBalanceSdg, decimal TotalDebitSdg, decimal TotalCreditSdg, decimal ClosingBalanceSdg,
    decimal? TodayRate, decimal? ClosingBalanceUsd, IReadOnlyList<StatementLineDto> Lines,
    decimal BalanceSdg, int DebtAlertDays, OverdueDto? Overdue, decimal BalanceUsd);

/// <summary>
/// Plan 09 §8: the customer's credits applied to the oldest invoices first (for this calculation only).
/// </summary>
/// <param name="AmountSdg">Unpaid part of invoices older than the alert days (D2).</param>
/// <param name="OldestUnpaidDate">Local date of the oldest invoice not fully covered.</param>
/// <param name="Days">Age of that invoice in days (D1).</param>
/// <param name="AmountUsd">The same unpaid part in USD, at each invoice's own rate (plan 12 §3.4).</param>
public record OverdueDto(decimal AmountSdg, DateOnly OldestUnpaidDate, int Days, decimal AmountUsd);

/// <summary>Autocomplete row of the customer transactions screen; <paramref name="Overdue"/> drives the red badge.</summary>
public record CustomerLookupDto(long Id, string Code, string Name, string? Mobile, decimal BalanceSdg, bool IsActive, OverdueDto? Overdue);

/// <summary>A row of the overdue customers list (sorted by days, most first).</summary>
/// <param name="BalanceUsd">The whole balance in USD at each invoice's own rate.</param>
public record OverdueCustomerDto(long Id, string Code, string Name, string? Mobile, decimal BalanceSdg, OverdueDto Overdue, decimal BalanceUsd);

/// <param name="DebtAlertDays">0 = the alert is off.</param>
public record CustomerSettingsDto(int DebtAlertDays, int Version);

/// <summary>One row of the customer import (C7): text as read from Excel, checked by the server. No balances (Q4).</summary>
public record CustomerImportRow(int RowNumber, string? Name, string? Mobile, string? Address);

public record CustomerImportRequest(IReadOnlyList<CustomerImportRow> Rows, Guid RequestId);

public record CustomerImportResult(bool IsValid, int RowCount, IReadOnlyList<ImportRowError> Errors, int Imported);

/// <summary>Administrator check: cached balance = Σ ledger for every customer.</summary>
public record BalanceCheckDto(int CustomersChecked, IReadOnlyList<string> Mismatches);

// ------------------------------------------------------------------ debt payments (سداد مديونية, plan 11 §5b)

/// <summary>A payment row: cash, a transfer into a company account, or the customer's cheque (Pending until it clears).</summary>
public record CustomerPaymentPartInput(Sales.PaymentMethodDto Method, Treasury.CurrencyDto Currency, decimal Amount, long? BankAccountId, long? BankId,
    string? ChequeNo, string? TransactionNo, DateOnly? ChequeDate, string? Notes);

public record CreateCustomerPaymentRequest(long CustomerId, string? Notes, IReadOnlyList<CustomerPaymentPartInput> Parts, Guid RequestId);

public record CustomerPaymentPartDto(int LineNo, Sales.PaymentMethodDto Method, Treasury.CurrencyDto Currency, decimal Amount, decimal AmountSdg,
    string? Account, string? Bank, string? ChequeNo, string? TransactionNo, DateOnly? ChequeDate, Treasury.ChequeStatusDto? ChequeStatus);

/// <param name="CreditedSdg">Cash and transfers (lowered the balance now); cheques count when they clear.</param>
public record CustomerPaymentDto(long Id, string PaymentNo, long CustomerId, string CustomerCode, string CustomerName, DateTime PaidAtUtc,
    decimal ExchangeRate, decimal AmountSdg, decimal AmountUsd, decimal CreditedSdg, decimal BalanceBeforeSdg, decimal BalanceAfterSdg,
    string AmountInWords, string? Notes, string? ReceivedBy, IReadOnlyList<CustomerPaymentPartDto> Parts);

public record CustomerPaymentQuery : PagedRequest
{
    public long? CustomerId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>An invoice not yet covered by the customer's payments (credits applied to the oldest first).</summary>
/// <param name="OpenUsd">What is unpaid, in USD at the invoice's own rate (plan 12 §3).</param>
public record CustomerOpenInvoiceDto(long InvoiceId, string InvoiceNo, DateTime DateUtc, decimal AmountSdg, decimal OpenSdg, int Days, decimal OpenUsd);

/// <param name="MaxPaymentSdg">Balance − pending cheques (plan 11 P11): the most the customer can pay now.</param>
public record CustomerDebtDto(long CustomerId, string Code, string Name, string? Mobile, decimal BalanceSdg, decimal? BalanceUsd,
    decimal PendingChequesSdg, decimal MaxPaymentSdg, decimal? TodayRate, OverdueDto? Overdue, IReadOnlyList<CustomerOpenInvoiceDto> OpenInvoices);
