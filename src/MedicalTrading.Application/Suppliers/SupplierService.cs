using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MedicalTrading.Application.Suppliers;

public interface ISupplierService
{
    Task<PagedResult<SupplierListItemDto>> SearchAsync(SupplierQuery query, CancellationToken cancellationToken = default);
    Task<SupplierDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<SupplierDto> CreateAsync(SaveSupplierRequest request, CancellationToken cancellationToken = default);
    Task<SupplierDto> UpdateAsync(long id, SaveSupplierRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SupplierLookupDto>> LookupAsync(string? q, CancellationToken cancellationToken = default);
    Task<SupplierStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);
    Task<SupplierSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<SupplierSettingsDto> UpdateSettingsAsync(SupplierSettingsDto request, CancellationToken cancellationToken = default);
    Task<SupplierImportResult> ValidateImportAsync(IReadOnlyList<SupplierImportRow> rows, CancellationToken cancellationToken = default);
    Task<SupplierImportResult> ImportAsync(SupplierImportRequest request, CancellationToken cancellationToken = default);
}

internal sealed class SupplierService(
    IApplicationDbContext db,
    IDbLocks locks,
    RateBook rates,
    IPurchaseService purchases,
    IMemoryCache cache) : ISupplierService
{
    public const int LookupSize = 15;
    public const int MaxImportRows = 5_000;

    // ------------------------------------------------------------ list, details

    public async Task<PagedResult<SupplierListItemDto>> SearchAsync(SupplierQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var suppliers = db.Suppliers.AsNoTracking();
        if (!query.IncludeInactive) suppliers = suppliers.Where(s => s.IsActive);
        if (Text.Clean(query.Search) is { } search) suppliers = Matching(suppliers, search);
        if (query.WithBalanceOnly) suppliers = suppliers.Where(s => s.BalanceSdg > 0);

        var due = await DueAsync(null, cancellationToken);
        if (query.DueOnly)
        {
            var dueIds = due.Keys.ToList();
            suppliers = suppliers.Where(s => dueIds.Contains(s.Id));
        }
        var total = await suppliers.CountAsync(cancellationToken);
        List<Supplier> page;
        if (query.DueOnly)
            page = [.. (await suppliers.ToListAsync(cancellationToken))
                .OrderByDescending(s => due[s.Id].Overdue).ThenByDescending(s => due[s.Id].Soon).Skip(query.Skip).Take(query.Take)];
        else
            page = await (query.WithBalanceOnly ? suppliers.OrderByDescending(s => s.BalanceSdg) : suppliers.OrderBy(s => s.Name))
                .ThenBy(s => s.Id).Skip(query.Skip).Take(query.Take).ToListAsync(cancellationToken);
        var rate = await rates.RateOnAsync(rates.Today, cancellationToken);
        return new PagedResult<SupplierListItemDto>([.. page.Select(s =>
        {
            var d = due.GetValueOrDefault(s.Id);
            return new SupplierListItemDto(s.Id, s.Code, s.Name, s.Phone, s.ContactPerson, (CurrencyDto)s.DefaultCurrency, s.PaymentTermsDays,
                s.BalanceSdg, RateBook.Usd(s.BalanceSdg, rate), d.Soon, d.Overdue, s.IsActive);
        })], query.Page, query.Take, total);
    }

    public async Task<SupplierDto> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var s = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new NotFoundException("Supplier", id);
        return await ToDtoAsync(s, cancellationToken);
    }

    private async Task<SupplierDto> ToDtoAsync(Supplier s, CancellationToken cancellationToken)
    {
        var rate = await rates.RateOnAsync(rates.Today, cancellationToken);
        var hasDocuments = await db.SupplierLedgerEntries.AnyAsync(e => e.SupplierId == s.Id, cancellationToken);
        return new SupplierDto(s.Id, s.Code, s.Name, s.Phone, s.ContactPerson, s.Address, (CurrencyDto)s.DefaultCurrency, s.PaymentTermsDays, s.Notes,
            s.IsActive, s.BalanceSdg, RateBook.Usd(s.BalanceSdg, rate), hasDocuments, s.Version);
    }

    public async Task<IReadOnlyList<SupplierLookupDto>> LookupAsync(string? q, CancellationToken cancellationToken = default)
    {
        var suppliers = db.Suppliers.AsNoTracking();
        if (Text.Clean(q) is { } search) suppliers = Matching(suppliers, search);
        return await suppliers.OrderByDescending(s => s.IsActive).ThenBy(s => s.Name).Take(LookupSize)
            .Select(s => new SupplierLookupDto(s.Id, s.Code, s.Name, s.Phone, (CurrencyDto)s.DefaultCurrency, s.PaymentTermsDays, s.BalanceSdg, s.IsActive))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Unpaid SDG value of each supplier's invoices due within the reminder days (Soon) and past due (Overdue).</summary>
    internal async Task<Dictionary<long, (decimal Soon, decimal Overdue)>> DueAsync(IReadOnlyCollection<long>? supplierIds,
        CancellationToken cancellationToken)
    {
        var today = rates.Today;
        var limit = today.AddDays(await ReminderDaysAsync(cancellationToken));
        var invoices = db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.Status == PurchaseInvoiceStatus.Posted && i.Paid < i.Total && i.DueDate <= limit);
        if (supplierIds is not null) invoices = invoices.Where(i => supplierIds.Contains(i.SupplierId));
        var rows = await invoices.Select(i => new { i.SupplierId, i.DueDate, i.Total, i.Paid, i.TotalSdg }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.SupplierId).ToDictionary(g => g.Key, g =>
        {
            static decimal Open(decimal total, decimal paid, decimal totalSdg) => total <= 0 ? 0 : RateBook.Round2((total - paid) / total * totalSdg);
            return (g.Where(r => r.DueDate >= today).Sum(r => Open(r.Total, r.Paid, r.TotalSdg)),
                g.Where(r => r.DueDate < today).Sum(r => Open(r.Total, r.Paid, r.TotalSdg)));
        });
    }

    internal async Task<int> ReminderDaysAsync(CancellationToken cancellationToken) =>
        await db.SupplierSettings.AsNoTracking().Select(s => (int?)s.DueReminderDays).FirstOrDefaultAsync(cancellationToken)
        ?? SupplierSettings.DefaultDueReminderDays;

    // ------------------------------------------------------------ create, update

    public async Task<SupplierDto> CreateAsync(SaveSupplierRequest request, CancellationToken cancellationToken = default)
    {
        var input = Validate(request);
        await using var transaction = await locks.BeginAsync(cancellationToken);
        await EnsureUniqueAsync(input, null, cancellationToken);
        var supplier = New(input, Supplier.FormatCode(await new NumberSequences(db, locks).NextAsync(NumberSequence.Supplier, cancellationToken)));
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await ToDtoAsync(supplier, cancellationToken);
    }

    public async Task<SupplierDto> UpdateAsync(long id, SaveSupplierRequest request, CancellationToken cancellationToken = default)
    {
        var input = Validate(request);
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, cancellationToken) ?? throw new NotFoundException("Supplier", id);
        if (supplier.Version != request.Version)
            throw new ConflictException("This supplier was changed by someone else. Reload and try again.");
        await EnsureUniqueAsync(input, id, cancellationToken);
        supplier.Name = input.Name;
        supplier.Phone = input.Phone;
        supplier.PhoneKey = Customer.MobileKeyOf(input.Phone);
        supplier.ContactPerson = input.Contact;
        supplier.Address = input.Address;
        supplier.DefaultCurrency = input.Currency;
        supplier.PaymentTermsDays = input.Terms;
        supplier.Notes = input.Notes;
        supplier.IsActive = request.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(supplier, cancellationToken);
    }

    private sealed record Input(string Name, string? Phone, string? Contact, string? Address, Currency Currency, int Terms, string? Notes);

    private static Input Validate(SaveSupplierRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Errors();
        var name = Text.Clean(request.Name);
        var phone = Text.Clean(request.Phone);
        if (name is null || name.Length > Supplier.NameMaxLength) errors.Add("Name", $"Enter the supplier name (at most {Supplier.NameMaxLength} characters).");
        if (phone is not null && !IsPhone(phone)) errors.Add("Phone", "Enter a valid phone number (digits, spaces, +, -).");
        if (Text.Clean(request.ContactPerson)?.Length > Supplier.ContactMaxLength) errors.Add("ContactPerson", "The contact person is too long.");
        if (Text.Clean(request.Address)?.Length > Supplier.AddressMaxLength) errors.Add("Address", "The address is too long.");
        if (Text.Clean(request.Notes)?.Length > Supplier.NotesMaxLength) errors.Add("Notes", "The notes are too long.");
        if (!Enum.IsDefined(request.DefaultCurrency)) errors.Add("DefaultCurrency", "Choose the currency.");
        if (request.PaymentTermsDays is < 0 or > Supplier.MaxPaymentTermsDays)
            errors.Add("PaymentTermsDays", $"Payment terms are 0 to {Supplier.MaxPaymentTermsDays} days.");
        errors.ThrowIfAny();
        return new Input(name!, phone, Text.Clean(request.ContactPerson), Text.Clean(request.Address), (Currency)request.DefaultCurrency,
            request.PaymentTermsDays, Text.Clean(request.Notes));
    }

    private static Supplier New(Input input, string code) => new()
    {
        Code = code, Name = input.Name, Phone = input.Phone, PhoneKey = Customer.MobileKeyOf(input.Phone), ContactPerson = input.Contact,
        Address = input.Address, DefaultCurrency = input.Currency, PaymentTermsDays = input.Terms, Notes = input.Notes,
    };

    /// <summary>P2: the name and the phone (when given) are unique.</summary>
    private async Task EnsureUniqueAsync(Input input, long? exceptId, CancellationToken cancellationToken)
    {
        if (await db.Suppliers.AnyAsync(s => s.Name == input.Name && s.Id != exceptId, cancellationToken))
            throw new ConflictException($"A supplier named {input.Name} already exists.");
        if (Customer.MobileKeyOf(input.Phone) is { } key
            && await db.Suppliers.AsNoTracking().Where(s => s.PhoneKey == key && s.Id != exceptId).Select(s => s.Code + " " + s.Name)
                .FirstOrDefaultAsync(cancellationToken) is { } owner)
            throw new ConflictException($"The phone {input.Phone} already belongs to supplier {owner}.");
    }

    // ------------------------------------------------------------ statement (كشف حساب مورد)

    public async Task<SupplierStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        if (from is { } f && to is { } t && f > t) throw new ValidationException("From", "The start date must be on or before the end date.");
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, cancellationToken) ?? throw new NotFoundException("Supplier", id);
        var entries = db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == id);
        decimal opening = 0;
        if (from is { } start)
        {
            var startUtc = rates.DayStartUtc(start);
            opening = await entries.Where(e => e.EntryDateUtc < startUtc).SumAsync(e => (decimal?)(e.CreditSdg - e.DebitSdg), cancellationToken) ?? 0;
            entries = entries.Where(e => e.EntryDateUtc >= startUtc);
        }
        if (to is { } end)
        {
            var endUtc = rates.DayStartUtc(end.AddDays(1));
            entries = entries.Where(e => e.EntryDateUtc < endUtc);
        }
        var rows = await entries.OrderBy(e => e.EntryDateUtc).ThenBy(e => e.Id).ToListAsync(cancellationToken);
        var balance = opening;
        var lines = rows.Select(e =>
        {
            balance += e.CreditSdg - e.DebitSdg;
            return new SupplierStatementLineDto(e.EntryDateUtc, (SupplierEntryTypeDto)e.EntryType, e.SourceId, e.DocumentNumber, e.Description,
                e.DebitSdg, e.CreditSdg, balance, e.UsdAmount, e.ExchangeRate);
        }).ToList();

        var invoiceIds = rows.Where(r => r.EntryType == SupplierEntryType.Invoice).Select(r => r.SourceId).Distinct().ToList();
        var invoices = new List<PurchaseInvoiceDto>();
        foreach (var invoiceId in invoiceIds) invoices.Add(await purchases.GetAsync(invoiceId, cancellationToken));
        var pending = await db.OutgoingCheques.Where(c => c.SupplierId == id && c.Status == ChequeStatus.Pending)
            .SumAsync(c => (decimal?)c.AmountSdg, cancellationToken) ?? 0;
        var rate = await rates.RateOnAsync(rates.Today, cancellationToken);
        return new SupplierStatementDto(supplier.Id, supplier.Code, supplier.Name, supplier.Phone, from, to, opening, rows.Sum(r => r.DebitSdg),
            rows.Sum(r => r.CreditSdg), balance, rate, RateBook.Usd(balance, rate), lines, supplier.BalanceSdg, pending, invoices,
            await PrintHeaders.LoadAsync(db, cancellationToken));
    }

    // ------------------------------------------------------------ settings

    public async Task<SupplierSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var s = await db.SupplierSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return new SupplierSettingsDto(s?.DueReminderDays ?? SupplierSettings.DefaultDueReminderDays, s?.Version ?? 0);
    }

    public async Task<SupplierSettingsDto> UpdateSettingsAsync(SupplierSettingsDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.DueReminderDays is < 0 or > SupplierSettings.MaxDueReminderDays)
            throw new ValidationException("DueReminderDays", $"Enter 0 to {SupplierSettings.MaxDueReminderDays} days.");
        var s = await db.SupplierSettings.FirstOrDefaultAsync(cancellationToken);
        if (s is null) db.SupplierSettings.Add(s = new SupplierSettings { Id = SupplierSettings.SingletonId });
        else if (s.Version != request.Version) throw new ConflictException("The settings were changed by someone else. Reload and try again.");
        s.DueReminderDays = request.DueReminderDays;
        await db.SaveChangesAsync(cancellationToken);
        return new SupplierSettingsDto(s.DueReminderDays, s.Version);
    }

    // ------------------------------------------------------------ import (P2)

    public async Task<SupplierImportResult> ValidateImportAsync(IReadOnlyList<SupplierImportRow> rows, CancellationToken cancellationToken = default)
    {
        var (parsed, errors) = await ParseAsync(rows, cancellationToken);
        return new SupplierImportResult(errors.Count == 0, parsed.Count, errors, 0);
    }

    public async Task<SupplierImportResult> ImportAsync(SupplierImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // The same file sent twice (a retry) imports once.
        var key = "supplier-import:" + request.RequestId.ToString("N");
        if (cache.TryGetValue(key, out SupplierImportResult? done) && done is not null) return done;
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var (parsed, errors) = await ParseAsync(request.Rows, cancellationToken);
        if (errors.Count > 0) return new SupplierImportResult(false, parsed.Count, errors, 0);
        var sequences = new NumberSequences(db, locks);
        foreach (var input in parsed)
            db.Suppliers.Add(New(input, Supplier.FormatCode(await sequences.NextAsync(NumberSequence.Supplier, cancellationToken))));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        var result = new SupplierImportResult(true, parsed.Count, [], parsed.Count);
        cache.Set(key, result, TimeSpan.FromHours(12));
        return result;
    }

    private async Task<(List<Input> Rows, List<ImportRowError> Errors)> ParseAsync(IReadOnlyList<SupplierImportRow>? rows,
        CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var parsed = new List<Input>();
        rows ??= [];
        if (rows.Count == 0) errors.Add(new ImportRowError(0, "The file has no suppliers."));
        if (rows.Count > MaxImportRows) errors.Add(new ImportRowError(0, $"At most {MaxImportRows} suppliers per file."));
        var names = (await db.Suppliers.AsNoTracking().Select(s => s.Name).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var phones = (await db.Suppliers.AsNoTracking().Where(s => s.PhoneKey != null).Select(s => s.PhoneKey!).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var row in rows.Take(MaxImportRows))
        {
            var currencyText = Text.Clean(row.Currency)?.ToUpperInvariant();
            var currency = currencyText is null or "SDG" or "ج.س" or "جنيه" ? CurrencyDto.Sdg : currencyText is "USD" or "$" or "دولار" ? CurrencyDto.Usd : (CurrencyDto)0;
            var terms = 0;
            if (Text.Clean(row.PaymentTermsDays) is { } t && !int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out terms)) terms = -1;
            try
            {
                var input = Validate(new SaveSupplierRequest(row.Name ?? "", row.Phone, row.ContactPerson, row.Address, currency, terms, null, true, 0));
                if (!names.Add(input.Name)) errors.Add(new ImportRowError(row.RowNumber, $"The supplier {input.Name} already exists (or is twice in the file)."));
                else if (Customer.MobileKeyOf(input.Phone) is { } key && !phones.Add(key))
                    errors.Add(new ImportRowError(row.RowNumber, $"The phone {input.Phone} already belongs to another supplier."));
                else parsed.Add(input);
            }
            catch (ValidationException ex)
            {
                errors.Add(new ImportRowError(row.RowNumber, string.Join(" ", ex.Errors.SelectMany(e => e.Value))));
            }
        }
        return (parsed, errors);
    }

    // ------------------------------------------------------------ helpers

    private static IQueryable<Supplier> Matching(IQueryable<Supplier> suppliers, string search)
    {
        var digits = Customer.MobileKeyOf(search) ?? "";
        return suppliers.Where(s => s.Name.Contains(search) || s.Code == search || (s.ContactPerson != null && s.ContactPerson.Contains(search))
            || (s.Phone != null && s.Phone.Contains(search)) || (digits.Length >= 3 && s.PhoneKey != null && s.PhoneKey.Contains(digits)));
    }

    private static bool IsPhone(string value) =>
        value.Length <= Supplier.PhoneMaxLength && value.Any(char.IsDigit) && value.All(c => char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')');
}
