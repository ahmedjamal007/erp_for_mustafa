using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MedicalTrading.Application.Customers;

public interface ICustomerService
{
    Task<PagedResult<CustomerListItemDto>> SearchAsync(CustomerQuery query, CancellationToken cancellationToken = default);
    Task<CustomerDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<CustomerDto> CreateAsync(SaveCustomerRequest request, CancellationToken cancellationToken = default);
    Task<CustomerDto> UpdateAsync(long id, SaveCustomerRequest request, CancellationToken cancellationToken = default);

    /// <summary>Only a customer without any transaction, and only by an administrator (plan 09 C5).</summary>
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Customers with exactly this name (the desktop warns before saving a duplicate, C4).</summary>
    Task<IReadOnlyList<CustomerListItemDto>> FindSameNameAsync(string name, long? exceptId, CancellationToken cancellationToken = default);

    Task<CustomerStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);

    Task<CustomerImportResult> ValidateImportAsync(IReadOnlyList<CustomerImportRow> rows, CancellationToken cancellationToken = default);
    Task<CustomerImportResult> ImportAsync(CustomerImportRequest request, CancellationToken cancellationToken = default);

    Task<BalanceCheckDto> CheckBalancesAsync(CancellationToken cancellationToken = default);

    /// <summary>Autocomplete of the customer transactions screen: name, phone or code; inactive customers included.</summary>
    Task<IReadOnlyList<CustomerLookupDto>> LookupAsync(string? q, CancellationToken cancellationToken = default);

    /// <summary>One customer as the autocomplete shows it (with the overdue badge); null when not found. Used by POS.</summary>
    Task<CustomerLookupDto?> GetLookupAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>All overdue customers, most days first (plan 09 §8, D1/D2/D4). Empty when the alert is off.</summary>
    Task<IReadOnlyList<OverdueCustomerDto>> GetOverdueAsync(CancellationToken cancellationToken = default);

    Task<CustomerSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<CustomerSettingsDto> UpdateSettingsAsync(CustomerSettingsDto request, CancellationToken cancellationToken = default);
}

internal sealed class CustomerService(
    IApplicationDbContext db,
    IDbLocks locks,
    IPermissionChecker permissions,
    TimeProvider clock,
    IMemoryCache cache,
    ILiveEvents live) : ICustomerService
{
    public const int MaxImportRows = 20_000;
    public const int LookupSize = 15;

    // ------------------------------------------------------------ queries

    public async Task<PagedResult<CustomerListItemDto>> SearchAsync(CustomerQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var customers = db.Customers.AsNoTracking().AsQueryable();
        if (!query.IncludeInactive) customers = customers.Where(c => c.IsActive);
        if (query.WithBalanceOnly) customers = customers.Where(c => c.BalanceSdg > 0);
        if (Clean(query.Search) is { } search)
            customers = Matching(customers, search);
        var total = await customers.CountAsync(cancellationToken);
        var ordered = query.WithBalanceOnly ? customers.OrderByDescending(c => c.BalanceSdg).ThenBy(c => c.Name) : customers.OrderBy(c => c.Name);
        var rows = await ordered.Skip(query.Skip).Take(query.Take).ToListAsync(cancellationToken);
        var usd = await UsdBalancesAsync(rows, cancellationToken);
        return new PagedResult<CustomerListItemDto>(
            [.. rows.Select(c => new CustomerListItemDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, usd.GetValueOrDefault(c.Id), c.IsActive))],
            query.Page, query.Take, total);
    }

    public async Task<CustomerDto> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new NotFoundException("Customer", id);
        var hasTransactions = await db.CustomerLedgerEntries.AnyAsync(e => e.CustomerId == id, cancellationToken);
        var usd = await UsdBalancesAsync([c], cancellationToken);
        return new CustomerDto(c.Id, c.Code, c.Name, c.Mobile, c.Phone2, c.Address, c.Notes, c.IsActive, c.BalanceSdg,
            usd.GetValueOrDefault(c.Id), hasTransactions, c.Version);
    }

    public async Task<IReadOnlyList<CustomerListItemDto>> FindSameNameAsync(string name, long? exceptId, CancellationToken cancellationToken = default)
    {
        var clean = Clean(name);
        if (clean is null) return [];
        var rows = await db.Customers.AsNoTracking().Where(c => c.Name == clean && c.Id != exceptId).Take(20).ToListAsync(cancellationToken);
        var usd = await UsdBalancesAsync(rows, cancellationToken);
        return [.. rows.Select(c => new CustomerListItemDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, usd.GetValueOrDefault(c.Id), c.IsActive))];
    }

    // ------------------------------------------------------------ changes

    public async Task<CustomerDto> CreateAsync(SaveCustomerRequest request, CancellationToken cancellationToken = default)
    {
        var input = Validate(request);
        await EnsureMobileFreeAsync(input.Mobile, null, cancellationToken);
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var customer = New(input, Customer.FormatCode(await NextNumberAsync(cancellationToken)));
        db.Customers.Add(customer);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await GetAsync(customer.Id, cancellationToken);
    }

    public async Task<CustomerDto> UpdateAsync(long id, SaveCustomerRequest request, CancellationToken cancellationToken = default)
    {
        var input = Validate(request);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Customer", id);
        if (customer.Version != request.Version)
            throw new ConflictException("This customer was changed by another user after you opened it. Reload and apply your changes again.");
        await EnsureMobileFreeAsync(input.Mobile, id, cancellationToken);
        if (customer.IsCashCustomer && !request.IsActive)
            throw new BusinessRuleException("The cash customer is built in and cannot be deactivated.");
        customer.Name = input.Name;
        customer.Mobile = input.Mobile;
        customer.MobileKey = Customer.MobileKeyOf(input.Mobile);
        customer.Phone2 = input.Phone2;
        customer.Address = input.Address;
        customer.Notes = input.Notes;
        customer.IsActive = request.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("Only an administrator can delete a customer. Deactivate it instead.");
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Customer", id);
        if (customer.IsCashCustomer)
            throw new BusinessRuleException("The cash customer is built in and cannot be deleted.");
        if (await db.CustomerLedgerEntries.AnyAsync(e => e.CustomerId == id, cancellationToken)
            || await db.SalesInvoices.AnyAsync(i => i.CustomerId == id, cancellationToken))
            throw new BusinessRuleException("This customer has transactions and cannot be deleted. Deactivate it instead.");
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------ statement

    public async Task<CustomerStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        if (from is { } f && to is { } t && f > t)
            throw new ValidationException("From", "The start date must be on or before the end date.");
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new NotFoundException("Customer", id);

        var entries = db.CustomerLedgerEntries.AsNoTracking().Where(e => e.CustomerId == id);
        decimal opening = 0;
        if (from is { } start)
        {
            var startUtc = DayStartUtc(start);
            opening = await entries.Where(e => e.EntryDateUtc < startUtc).SumAsync(e => (decimal?)(e.DebitSdg - e.CreditSdg), cancellationToken) ?? 0;
            entries = entries.Where(e => e.EntryDateUtc >= startUtc);
        }
        DateTime? periodEndUtc = null;
        if (to is { } end)
        {
            var endUtc = DayStartUtc(end.AddDays(1));
            periodEndUtc = endUtc;
            entries = entries.Where(e => e.EntryDateUtc < endUtc);
        }
        var rows = await entries.OrderBy(e => e.EntryDateUtc).ThenBy(e => e.Id).ToListAsync(cancellationToken);

        // The running balance follows the statement's own order (by business date), not the posting order.
        var balance = opening;
        var lines = rows.Select(e =>
        {
            balance += e.DebitSdg - e.CreditSdg;
            return new StatementLineDto(e.EntryDateUtc, (CustomerEntryTypeDto)e.EntryType, e.SourceId, e.DocumentNumber, e.Description,
                e.DebitSdg, e.CreditSdg, balance, e.UsdAmount, e.ExchangeRate);
        }).ToList();
        var rate = await TodayRateAsync(cancellationToken);
        var alertDays = await AlertDaysAsync(cancellationToken);
        var overdue = await OverdueAsync(alertDays, [id], cancellationToken);
        // Plan 12 §3: USD at each open invoice's own rate, never today's.
        var now = CustomerDebts.Usd((await CustomerDebts.LoadAsync(db, [id], null, cancellationToken)).GetValueOrDefault(id) ?? []);
        var closing = periodEndUtc is null ? now
            : CustomerDebts.Usd((await CustomerDebts.LoadAsync(db, [id], periodEndUtc, cancellationToken)).GetValueOrDefault(id) ?? []);
        return new CustomerStatementDto(customer.Id, customer.Code, customer.Name, customer.Mobile, from, to, opening,
            rows.Sum(r => r.DebitSdg), rows.Sum(r => r.CreditSdg), balance, rate, closing, lines,
            customer.BalanceSdg, alertDays, overdue.GetValueOrDefault(id), now);
    }

    // ------------------------------------------------------------ import (C7)

    private sealed record ParsedRow(int RowNumber, Input Input);

    public async Task<CustomerImportResult> ValidateImportAsync(IReadOnlyList<CustomerImportRow> rows, CancellationToken cancellationToken = default)
    {
        var errors = (await ParseAsync(rows, cancellationToken)).Errors;
        return new CustomerImportResult(errors.Count == 0, rows?.Count ?? 0, errors, 0);
    }

    public async Task<CustomerImportResult> ImportAsync(CustomerImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = "customer-import:" + request.RequestId.ToString("N");
        if (cache.TryGetValue(key, out CustomerImportResult? done) && done is not null)
            return done; // the same file sent twice (double click, retry) is imported once

        var (parsed, errors) = await ParseAsync(request.Rows, cancellationToken);
        if (errors.Count > 0)
            return new CustomerImportResult(false, request.Rows.Count, errors, 0);

        await using var transaction = await locks.BeginAsync(cancellationToken);
        foreach (var row in parsed)
            db.Customers.Add(New(row.Input, Customer.FormatCode(await NextNumberAsync(cancellationToken))));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        var result = new CustomerImportResult(true, request.Rows.Count, [], parsed.Count);
        cache.Set(key, result, TimeSpan.FromHours(12));
        return result;
    }

    private async Task<(List<ParsedRow> Rows, List<ImportRowError> Errors)> ParseAsync(IReadOnlyList<CustomerImportRow>? rows,
        CancellationToken cancellationToken)
    {
        var parsed = new List<ParsedRow>();
        var errors = new List<ImportRowError>();
        if (rows is null || rows.Count == 0) { errors.Add(new ImportRowError(0, "The file has no rows.")); return (parsed, errors); }
        if (rows.Count > MaxImportRows) { errors.Add(new ImportRowError(0, $"At most {MaxImportRows} customers can be imported at once.")); return (parsed, errors); }
        foreach (var row in rows)
        {
            try
            {
                parsed.Add(new ParsedRow(row.RowNumber, Validate(new SaveCustomerRequest(row.Name ?? "", row.Mobile, null, row.Address, null, true, 0))));
            }
            catch (ValidationException ex)
            {
                errors.Add(new ImportRowError(row.RowNumber, string.Join("; ", ex.Errors.SelectMany(e => e.Value))));
            }
        }

        // One customer per mobile (C2): not twice in the file, and not one that a customer already has.
        var keyed = parsed.Select(r => (Row: r, Key: Customer.MobileKeyOf(r.Input.Mobile))).Where(x => x.Key is not null).ToList();
        foreach (var group in keyed.GroupBy(x => x.Key).Where(g => g.Count() > 1))
            foreach (var x in group.Skip(1))
                errors.Add(new ImportRowError(x.Row.RowNumber,
                    $"The mobile {x.Row.Input.Mobile} is already in row {group.First().Row.RowNumber} of this file."));
        var keys = keyed.Select(x => x.Key!).Distinct().ToList();
        var taken = new Dictionary<string, string>();
        foreach (var chunk in keys.Chunk(500))
            foreach (var c in await db.Customers.AsNoTracking().Where(c => c.MobileKey != null && chunk.Contains(c.MobileKey))
                         .Select(c => new { c.MobileKey, c.Code, c.Name }).ToListAsync(cancellationToken))
                taken[c.MobileKey!] = $"{c.Code} {c.Name}";
        foreach (var x in keyed.Where(x => taken.ContainsKey(x.Key!)))
            errors.Add(new ImportRowError(x.Row.RowNumber, $"The mobile {x.Row.Input.Mobile} already belongs to customer {taken[x.Key!]}."));
        errors.Sort((a, b) => a.RowNumber.CompareTo(b.RowNumber));
        return (parsed, errors);
    }

    // ------------------------------------------------------------ balance check

    public async Task<BalanceCheckDto> CheckBalancesAsync(CancellationToken cancellationToken = default)
    {
        if (!await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("Only an administrator can run the balance check.");
        var sums = await db.CustomerLedgerEntries.AsNoTracking().GroupBy(e => e.CustomerId)
            .Select(g => new { CustomerId = g.Key, Sum = g.Sum(e => e.DebitSdg - e.CreditSdg) })
            .ToDictionaryAsync(x => x.CustomerId, x => x.Sum, cancellationToken);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Code, c.BalanceSdg }).ToListAsync(cancellationToken);
        var mismatches = customers.Where(c => c.BalanceSdg != sums.GetValueOrDefault(c.Id))
            .Select(c => $"{c.Code}: balance {c.BalanceSdg.ToString("N2", CultureInfo.InvariantCulture)}, ledger {sums.GetValueOrDefault(c.Id).ToString("N2", CultureInfo.InvariantCulture)}")
            .ToList();
        return new BalanceCheckDto(customers.Count, mismatches);
    }

    // ------------------------------------------------------------ lookup, overdue, settings (plan 09 §8)

    public async Task<IReadOnlyList<CustomerLookupDto>> LookupAsync(string? q, CancellationToken cancellationToken = default)
    {
        if (Clean(q) is not { } search) return [];
        var rows = await Matching(db.Customers.AsNoTracking(), search)
            .OrderByDescending(c => c.Code == search || c.Mobile == search).ThenByDescending(c => c.IsActive).ThenBy(c => c.Name)
            .Take(LookupSize)
            .Select(c => new { c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, c.IsActive })
            .ToListAsync(cancellationToken);
        var overdue = await OverdueAsync(await AlertDaysAsync(cancellationToken), [.. rows.Select(r => r.Id)], cancellationToken);
        return [.. rows.Select(c => new CustomerLookupDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, c.IsActive, overdue.GetValueOrDefault(c.Id)))];
    }

    public async Task<CustomerLookupDto?> GetLookupAsync(long id, CancellationToken cancellationToken = default)
    {
        var c = await db.Customers.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Code, x.Name, x.Mobile, x.BalanceSdg, x.IsActive }).FirstOrDefaultAsync(cancellationToken);
        if (c is null) return null;
        var overdue = await OverdueAsync(await AlertDaysAsync(cancellationToken), [id], cancellationToken);
        return new CustomerLookupDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, c.IsActive, overdue.GetValueOrDefault(id));
    }

    public async Task<IReadOnlyList<OverdueCustomerDto>> GetOverdueAsync(CancellationToken cancellationToken = default)
    {
        var debts = new Dictionary<long, List<OpenDebt>>();
        var overdue = await OverdueAsync(await AlertDaysAsync(cancellationToken), null, cancellationToken, debts);
        if (overdue.Count == 0) return [];
        var ids = overdue.Keys.ToList();
        var customers = new List<OverdueCustomerDto>();
        foreach (var chunk in ids.Chunk(500))
            customers.AddRange((await db.Customers.AsNoTracking().Where(c => chunk.Contains(c.Id))
                    .Select(c => new { c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg }).ToListAsync(cancellationToken))
                .Select(c => new OverdueCustomerDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, overdue[c.Id], CustomerDebts.Usd(debts[c.Id]))));
        return [.. customers.OrderByDescending(c => c.Overdue.Days).ThenByDescending(c => c.Overdue.AmountSdg).ThenBy(c => c.Name)];
    }

    public async Task<CustomerSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var s = await db.CustomerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return s is null ? new CustomerSettingsDto(CustomerSettings.DefaultDebtAlertDays, 0) : new CustomerSettingsDto(s.DebtAlertDays, s.Version);
    }

    public async Task<CustomerSettingsDto> UpdateSettingsAsync(CustomerSettingsDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.DebtAlertDays is < 0 or > CustomerSettings.MaxDebtAlertDays)
            throw new ValidationException("DebtAlertDays", $"Enter a number of days from 0 (alert off) to {CustomerSettings.MaxDebtAlertDays}.");
        var settings = await db.CustomerSettings.FirstOrDefaultAsync(cancellationToken);
        if (settings is null)
        {
            settings = new CustomerSettings { Id = CustomerSettings.SingletonId };
            db.CustomerSettings.Add(settings);
        }
        else if (settings.Version != request.Version)
            throw new ConflictException("The customer settings were changed by another user. Reload and try again.");
        settings.DebtAlertDays = request.DebtAlertDays;
        await db.SaveChangesAsync(cancellationToken);
        live.Publish(Contracts.ApiRoutes.Notifications.CustomerAlertsChangedEvent); // open screens reload their alerts at once
        return new CustomerSettingsDto(settings.DebtAlertDays, settings.Version);
    }

    private async Task<int> AlertDaysAsync(CancellationToken cancellationToken) =>
        await db.CustomerSettings.AsNoTracking().Select(s => (int?)s.DebtAlertDays).FirstOrDefaultAsync(cancellationToken)
        ?? CustomerSettings.DefaultDebtAlertDays;

    /// <summary>
    /// Overdue customers among <paramref name="customerIds"/> (null = all). Payments settle the invoice they were made on, then the
    /// oldest debts first (<see cref="CustomerDebts"/>); the unpaid part of debts dated before today − N days is overdue, and the oldest
    /// of them gives the age. <paramref name="debtsOut"/>, when given, receives the open debts of each overdue customer.
    /// </summary>
    private async Task<Dictionary<long, OverdueDto>> OverdueAsync(int alertDays, IReadOnlyCollection<long>? customerIds,
        CancellationToken cancellationToken, Dictionary<long, List<OpenDebt>>? debtsOut = null)
    {
        var result = new Dictionary<long, OverdueDto>();
        if (alertDays <= 0 || customerIds is { Count: 0 }) return result;
        var today = Today();
        var cutoffUtc = DayStartUtc(today.AddDays(-alertDays));

        // Only customers who owe something and have a debt older than the cut-off can be overdue.
        var owing = db.Customers.AsNoTracking().Where(c => c.BalanceSdg > 0);
        if (customerIds is not null) owing = owing.Where(c => customerIds.Contains(c.Id));
        var owingIds = owing.Select(c => c.Id);
        var candidates = await db.CustomerLedgerEntries.AsNoTracking()
            .Where(e => owingIds.Contains(e.CustomerId) && e.DebitSdg > 0 && e.EntryDateUtc < cutoffUtc)
            .Select(e => e.CustomerId).Distinct().ToListAsync(cancellationToken);
        if (candidates.Count == 0) return result;

        foreach (var (customerId, debts) in await CustomerDebts.LoadAsync(db, candidates, null, cancellationToken))
        {
            var old = debts.Where(d => d.DateUtc < cutoffUtc).ToList();
            if (old.Count == 0) continue;
            var date = LocalDate(old[0].DateUtc);
            result[customerId] = new OverdueDto(old.Sum(d => d.OpenSdg), date, today.DayNumber - date.DayNumber, CustomerDebts.Usd(old));
            if (debtsOut is not null) debtsOut[customerId] = debts;
        }
        return result;
    }

    /// <summary>USD balance per customer at each open invoice's own rate (plan 12 §3); customers who owe nothing are left out (0).</summary>
    private async Task<Dictionary<long, decimal>> UsdBalancesAsync(IEnumerable<Customer> customers, CancellationToken cancellationToken)
    {
        var owing = customers.Where(c => c.BalanceSdg > 0).Select(c => c.Id).ToList();
        if (owing.Count == 0) return [];
        return (await CustomerDebts.LoadAsync(db, owing, null, cancellationToken)).ToDictionary(x => x.Key, x => CustomerDebts.Usd(x.Value));
    }

    private static IQueryable<Customer> Matching(IQueryable<Customer> customers, string search)
    {
        var digits = Customer.MobileKeyOf(search) ?? "";
        return customers.Where(c => c.Name.Contains(search) || c.Code == search
            || (c.Mobile != null && c.Mobile.Contains(search)) || (digits.Length >= 3 && c.MobileKey != null && c.MobileKey.Contains(digits)));
    }

    private DateOnly Today() => LocalDate(clock.GetUtcNow().UtcDateTime);

    private DateOnly LocalDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), clock.LocalTimeZone));

    // ------------------------------------------------------------ helpers

    private sealed record Input(string Name, string? Mobile, string? Phone2, string? Address, string? Notes);

    private static Input Validate(SaveCustomerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var name = Clean(request.Name);
        var mobile = Clean(request.Mobile);
        var phone2 = Clean(request.Phone2);
        var address = Clean(request.Address);
        var notes = Clean(request.Notes);
        if (name is null || name.Length > Customer.NameMaxLength) errors["Name"] = [$"Enter the customer name (at most {Customer.NameMaxLength} characters)."];
        if (mobile is not null && !IsPhone(mobile)) errors["Mobile"] = ["Enter a valid mobile number (digits, spaces, +, -)."];
        if (phone2 is not null && !IsPhone(phone2)) errors["Phone2"] = ["Enter a valid phone number (digits, spaces, +, -)."];
        if (address?.Length > Customer.AddressMaxLength) errors["Address"] = [$"The address must be at most {Customer.AddressMaxLength} characters."];
        if (notes?.Length > Customer.NotesMaxLength) errors["Notes"] = [$"Notes must be at most {Customer.NotesMaxLength} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return new Input(name!, mobile, phone2, address, notes);
    }

    private static Customer New(Input input, string code) => new()
    {
        Code = code, Name = input.Name, Mobile = input.Mobile, MobileKey = Customer.MobileKeyOf(input.Mobile), Phone2 = input.Phone2, Address = input.Address, Notes = input.Notes,
    };

    /// <summary>One customer per mobile (plan 09 C2). The unique index catches two users saving the same number at once.</summary>
    private async Task EnsureMobileFreeAsync(string? mobile, long? exceptId, CancellationToken cancellationToken)
    {
        if (Customer.MobileKeyOf(mobile) is not { } key) return;
        var owner = await db.Customers.AsNoTracking().Where(c => c.MobileKey == key && c.Id != exceptId)
            .Select(c => new { c.Code, c.Name }).FirstOrDefaultAsync(cancellationToken);
        if (owner is not null)
            throw new ConflictException($"The mobile {mobile} already belongs to customer {owner.Code} {owner.Name}.");
    }

    private async Task<long> NextNumberAsync(CancellationToken cancellationToken)
    {
        await locks.LockSequenceAsync(NumberSequence.Customer, cancellationToken);
        var sequence = db.NumberSequences.Local.FirstOrDefault(s => s.Name == NumberSequence.Customer)
            ?? await db.NumberSequences.FirstOrDefaultAsync(s => s.Name == NumberSequence.Customer, cancellationToken);
        if (sequence is null)
        {
            sequence = new NumberSequence { Name = NumberSequence.Customer };
            db.NumberSequences.Add(sequence);
        }
        return sequence.NextValue++;
    }

    /// <summary>Today's SDG per USD (the latest rate in effect), or null when none was ever entered.</summary>
    private async Task<decimal?> TodayRateAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.ExchangeRates.AsNoTracking().Where(r => r.EffectiveFromUtc <= now)
            .OrderByDescending(r => r.EffectiveFromUtc).ThenByDescending(r => r.Id)
            .Select(r => (decimal?)r.SdgPerUsd).FirstOrDefaultAsync(cancellationToken);
    }

    private DateTime DayStartUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, clock.LocalTimeZone);
    }

    private static bool IsPhone(string value) =>
        value.Length <= Customer.PhoneMaxLength && value.Any(char.IsDigit) && value.All(c => char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')');

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
