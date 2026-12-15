using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;

namespace MedicalTrading.Contracts.Customers;

/// <param name="BalanceUsd">SDG balance ÷ today's rate (plan 09 Q1); null when no exchange rate exists yet.</param>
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

public enum CustomerEntryTypeDto { Invoice = 1, InvoicePayment = 2, DebtPayment = 3, ChequeCleared = 4, Return = 5 }

/// <param name="SourceId">The document's id (e.g. the invoice), to open its details.</param>
public record StatementLineDto(
    DateTime EntryDateUtc, CustomerEntryTypeDto EntryType, long SourceId, string DocumentNumber, string? Description,
    decimal DebitSdg, decimal CreditSdg, decimal BalanceSdg, decimal UsdAmount, decimal ExchangeRate);

/// <summary>كشف حساب (plan 09 §4). Dates are local calendar days of the Main Computer, inclusive; null = from the start / until now.</summary>
/// <param name="TodayRate">Today's SDG per USD; null when no rate exists yet.</param>
/// <param name="Overdue">Null when the customer is not overdue (or the alert is off). Always for today, whatever the period.</param>
public record CustomerStatementDto(
    long CustomerId, string Code, string Name, string? Mobile, DateOnly? From, DateOnly? To,
    decimal OpeningBalanceSdg, decimal TotalDebitSdg, decimal TotalCreditSdg, decimal ClosingBalanceSdg,
    decimal? TodayRate, decimal? ClosingBalanceUsd, IReadOnlyList<StatementLineDto> Lines,
    decimal BalanceSdg, int DebtAlertDays, OverdueDto? Overdue);

/// <summary>
/// Plan 09 §8: the customer's credits applied to the oldest invoices first (for this calculation only).
/// </summary>
/// <param name="AmountSdg">Unpaid part of invoices older than the alert days (D2).</param>
/// <param name="OldestUnpaidDate">Local date of the oldest invoice not fully covered.</param>
/// <param name="Days">Age of that invoice in days (D1).</param>
public record OverdueDto(decimal AmountSdg, DateOnly OldestUnpaidDate, int Days);

/// <summary>Autocomplete row of the customer transactions screen; <paramref name="Overdue"/> drives the red badge.</summary>
public record CustomerLookupDto(long Id, string Code, string Name, string? Mobile, decimal BalanceSdg, bool IsActive, OverdueDto? Overdue);

/// <summary>A row of the overdue customers list (sorted by days, most first).</summary>
public record OverdueCustomerDto(long Id, string Code, string Name, string? Mobile, decimal BalanceSdg, OverdueDto Overdue);

/// <param name="DebtAlertDays">0 = the alert is off.</param>
public record CustomerSettingsDto(int DebtAlertDays, int Version);

/// <summary>One row of the customer import (C7): text as read from Excel, checked by the server. No balances (Q4).</summary>
public record CustomerImportRow(int RowNumber, string? Name, string? Mobile, string? Address);

public record CustomerImportRequest(IReadOnlyList<CustomerImportRow> Rows, Guid RequestId);

public record CustomerImportResult(bool IsValid, int RowCount, IReadOnlyList<ImportRowError> Errors, int Imported);

/// <summary>Administrator check: cached balance = Σ ledger for every customer.</summary>
public record BalanceCheckDto(int CustomersChecked, IReadOnlyList<string> Mismatches);
