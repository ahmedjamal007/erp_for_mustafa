using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Suppliers;

public interface ISupplierPaymentService
{
    /// <summary>سداد للموردين. A repeated RequestId returns the first payment.</summary>
    Task<SupplierPaymentDto> CreateAsync(CreateSupplierPaymentRequest request, CancellationToken cancellationToken = default);
    Task<SupplierPaymentDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<SupplierPaymentDto>> SearchAsync(SupplierPaymentQuery query, CancellationToken cancellationToken = default);

    /// <summary>The voucher (سند صرف); a real print is counted and later ones are marked as a copy.</summary>
    Task<VoucherPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default);

    Task<PaymentOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default);

    Task<PagedResult<OutgoingChequeDto>> SearchChequesAsync(OutgoingChequeQuery query, CancellationToken cancellationToken = default);
    Task<OutgoingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken cancellationToken = default);
    Task<OutgoingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken cancellationToken = default);
}

internal sealed class SupplierPaymentService(
    IApplicationDbContext db,
    IDbLocks locks,
    IPermissionChecker permissions,
    SupplierAccounts accounts,
    RateBook rates) : ISupplierPaymentService
{
    public async Task<SupplierPaymentDto> CreateAsync(CreateSupplierPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty) throw new ValidationException("RequestId", "A request id is required.");
        if (await db.SupplierPayments.Where(p => p.RequestId == request.RequestId).Select(p => (long?)p.Id).FirstOrDefaultAsync(cancellationToken)
            is { } existing)
            return await GetAsync(existing, cancellationToken);

        var errors = new Errors();
        var parts = request.Parts ?? [];
        if (parts.Count == 0) errors.Add("Parts", "Enter how the money was paid.");
        // P12: may be dated in the past (entered late), never in the future.
        if (request.PaymentDate > rates.Today) errors.Add("PaymentDate", "The payment date cannot be in the future.");
        if (Text.Clean(request.Notes)?.Length > SupplierPayment.NotesMaxLength) errors.Add("Notes", "The notes are too long.");

        long id;
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            await locks.LockSuppliersAsync([request.SupplierId], cancellationToken);
            if (await db.SupplierPayments.Where(p => p.RequestId == request.RequestId).Select(p => (long?)p.Id).FirstOrDefaultAsync(cancellationToken)
                is { } saved)
                return await GetAsync(saved, cancellationToken);
            var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == request.SupplierId, cancellationToken)
                ?? throw new ValidationException("SupplierId", "Choose the supplier.");
            await accounts.ValidatePartsAsync(parts, errors, cancellationToken);
            errors.ThrowIfAny();
            var payment = await accounts.PayAsync(supplier, request.PaymentDate, request.Notes, parts, request.Allocations ?? [], request.RequestId, null,
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await accounts.ApplyCreditAsync(supplier.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            id = payment.Id;
        }
        return await GetAsync(id, cancellationToken);
    }

    public Task<PaymentOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default) => PaymentOptions.LoadAsync(db, rates, cancellationToken);

    public async Task<SupplierPaymentDto> GetAsync(long id, CancellationToken cancellationToken = default) =>
        (await LoadAsync(db.SupplierPayments.Where(p => p.Id == id), cancellationToken)).FirstOrDefault() ?? throw new NotFoundException("Payment", id);

    public async Task<PagedResult<SupplierPaymentDto>> SearchAsync(SupplierPaymentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var payments = db.SupplierPayments.AsNoTracking();
        if (query.SupplierId is { } supplierId) payments = payments.Where(p => p.SupplierId == supplierId);
        if (query.From is { } from) payments = payments.Where(p => p.PaymentDate >= from);
        if (query.To is { } to) payments = payments.Where(p => p.PaymentDate <= to);
        if (Text.Clean(query.Search) is { } search)
            payments = payments.Where(p => p.PaymentNo.Contains(search) || db.Suppliers.Any(s => s.Id == p.SupplierId && s.Name.Contains(search))
                || p.Parts.Any(x => x.ChequeNo == search || x.TransactionNo == search));
        var total = await payments.CountAsync(cancellationToken);
        var page = payments.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.Id).Skip(query.Skip).Take(query.Take);
        var items = await LoadAsync(page, cancellationToken);
        return new PagedResult<SupplierPaymentDto>([.. items.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.Id)], query.Page, query.Take, total);
    }

    private async Task<List<SupplierPaymentDto>> LoadAsync(IQueryable<SupplierPayment> query, CancellationToken cancellationToken)
    {
        var payments = await query.AsNoTracking().Include(p => p.Parts).Include(p => p.Allocations).ToListAsync(cancellationToken);
        if (payments.Count == 0) return [];
        var supplierIds = payments.Select(p => p.SupplierId).Distinct().ToList();
        var suppliers = await db.Suppliers.AsNoTracking().Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        var accountIds = payments.SelectMany(p => p.Parts).Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accountsById = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var chequeIds = payments.SelectMany(p => p.Parts).Where(p => p.OutgoingChequeId != null).Select(p => p.OutgoingChequeId!.Value).ToList();
        var cheques = await db.OutgoingCheques.AsNoTracking().Where(c => chequeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Status, cancellationToken);
        var invoiceIds = payments.SelectMany(p => p.Allocations).Select(a => a.PurchaseInvoiceId).Distinct().ToList();
        var invoices = await db.PurchaseInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id))
            .Select(i => new { i.Id, i.InvoiceNo, i.SupplierInvoiceNo, i.Currency }).ToDictionaryAsync(i => i.Id, cancellationToken);
        var userIds = payments.Select(p => p.CreatedByUserId).Distinct().ToList();
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return [.. payments.Select(p =>
        {
            var s = suppliers[p.SupplierId];
            return new SupplierPaymentDto(p.Id, p.PaymentNo, s.Id, s.Code, s.Name, p.PaymentDate, p.ExchangeRate, p.ValueSdg, p.LedgerSdg, p.UnallocatedSdg,
                p.Notes, p.CreatedAtUtc, p.CreatedByUserId is { } u ? users.GetValueOrDefault(u) : null, p.PurchaseInvoiceId,
                [.. p.Parts.OrderBy(x => x.LineNo).Select(x => new SupplierPaymentPartDto(x.LineNo, (PaymentMethodDto)x.Method, (CurrencyDto)x.Currency,
                    x.Amount, x.AmountSdg, x.BankAccountId is { } a && accountsById.TryGetValue(a, out var account) ? account.Display : null, x.ChequeNo,
                    x.ChequeDate, x.TransactionNo, x.OutgoingChequeId is { } c && cheques.TryGetValue(c, out var st) ? (ChequeStatusDto)st : null))],
                [.. p.Allocations.OrderBy(a => a.Id).Select(a =>
                {
                    var i = invoices[a.PurchaseInvoiceId];
                    return new SupplierPaymentAllocationDto(i.Id, i.InvoiceNo, i.SupplierInvoiceNo, (CurrencyDto)i.Currency, a.Amount);
                })]);
        })];
    }

    public async Task<VoucherPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default)
    {
        var payment = await db.SupplierPayments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new NotFoundException("Payment", id);
        var isCopy = payment.PrintCount > 0;
        if (!preview)
        {
            payment.PrintCount++;
            await db.SaveChangesAsync(cancellationToken);
        }
        var dto = await GetAsync(id, cancellationToken);
        // Balance before / after this payment, from the ledger line it posted.
        var entry = await db.SupplierLedgerEntries.AsNoTracking()
            .Where(e => e.EntryType == SupplierEntryType.Payment && e.SourceId == id).FirstOrDefaultAsync(cancellationToken);
        var after = entry?.BalanceAfterSdg ?? 0;
        var before = after + (entry?.DebitSdg ?? 0);
        var settles = dto.Allocations.Select(a => $"{a.InvoiceNo} ({a.SupplierInvoiceNo}): {a.Amount:N2} {(a.Currency == CurrencyDto.Usd ? "USD" : "SDG")}")
            .ToList();
        return new VoucherPrintDto(VoucherKindDto.SupplierPayment, dto.PaymentNo, rates.MomentOf(dto.PaymentDate), dto.SupplierCode, dto.SupplierName,
            dto.ValueSdg, RateBook.Usd(dto.ValueSdg, dto.ExchangeRate) ?? 0, dto.ExchangeRate, ArabicAmountInWords.Sdg(dto.ValueSdg),
            [.. dto.Parts.Select(p => new VoucherLineDto(p.Method, p.Currency, p.Amount, Details(p.Account, p.ChequeNo, p.ChequeDate, p.TransactionNo)))],
            before, after, dto.CreatedBy, dto.Notes, settles, await PrintHeaders.LoadAsync(db, cancellationToken), isCopy);
    }

    internal static string? Details(string? account, string? chequeNo, DateOnly? chequeDate, string? transactionNo)
    {
        var parts = new List<string>();
        if (account is not null) parts.Add(account);
        if (chequeNo is not null) parts.Add($"شيك رقم {chequeNo}" + (chequeDate is { } d ? $" بتاريخ {d:yyyy-MM-dd}" : ""));
        if (transactionNo is not null) parts.Add($"رقم العملية {transactionNo}");
        return parts.Count == 0 ? null : string.Join(" - ", parts);
    }

    // ------------------------------------------------------------ our cheques

    public async Task<PagedResult<OutgoingChequeDto>> SearchChequesAsync(OutgoingChequeQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cheques = db.OutgoingCheques.AsNoTracking();
        if (query.Status is { } status) cheques = cheques.Where(c => c.Status == (ChequeStatus)status);
        if (query.BankAccountId is { } account) cheques = cheques.Where(c => c.BankAccountId == account);
        if (query.From is { } from) cheques = cheques.Where(c => c.ChequeDate >= from);
        if (query.To is { } to) cheques = cheques.Where(c => c.ChequeDate <= to);
        if (Text.Clean(query.Search) is { } search)
            cheques = cheques.Where(c => c.ChequeNo.Contains(search) || db.Suppliers.Any(s => s.Id == c.SupplierId && s.Name.Contains(search))
                || db.SupplierPayments.Any(p => p.Id == c.SupplierPaymentId && p.PaymentNo.Contains(search)));
        var total = await cheques.CountAsync(cancellationToken);
        var ids = await cheques.OrderBy(c => c.Status).ThenBy(c => c.ChequeDate).ThenBy(c => c.Id).Skip(query.Skip).Take(query.Take)
            .Select(c => c.Id).ToListAsync(cancellationToken);
        var items = await ChequesAsync(ids, cancellationToken);
        return new PagedResult<OutgoingChequeDto>([.. ids.Select(i => items[i])], query.Page, query.Take, total);
    }

    private async Task<Dictionary<long, OutgoingChequeDto>> ChequesAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken) =>
        (await (from c in db.OutgoingCheques.AsNoTracking()
                where ids.Contains(c.Id)
                join a in db.BankAccounts.AsNoTracking() on c.BankAccountId equals a.Id
                join s in db.Suppliers.AsNoTracking() on c.SupplierId equals s.Id
                join p in db.SupplierPayments.AsNoTracking() on c.SupplierPaymentId equals p.Id
                select new { c, a, s.Code, s.Name, p.PaymentNo }).ToListAsync(cancellationToken))
        .ToDictionary(x => x.c.Id, x => new OutgoingChequeDto(x.c.Id, x.c.BankAccountId, x.a.Display, x.c.ChequeNo, (CurrencyDto)x.c.Currency, x.c.Amount,
            x.c.AmountSdg, x.c.ChequeDate, x.c.SupplierId, x.Code, x.Name, x.c.SupplierPaymentId, x.PaymentNo, (ChequeStatusDto)x.c.Status, x.c.IssuedAtUtc,
            x.c.DecidedAtUtc, x.c.Notes, x.c.Version));

    public async Task<OutgoingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await DecideAsync(id, request.Version, (cheque, ct) => accounts.ClearAsync(cheque, request.Confirmed, ct), cancellationToken);
        return (await ChequesAsync([id], cancellationToken))[id];
    }

    public async Task<OutgoingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Text.Clean(request.Reason)?.Length > 200) throw new ValidationException("Reason", "The reason is too long.");
        await DecideAsync(id, request.Version, (cheque, ct) => accounts.BounceAsync(cheque, request.Reason, ct), cancellationToken);
        return (await ChequesAsync([id], cancellationToken))[id];
    }

    private async Task DecideAsync(long id, int version, Func<OutgoingCheque, CancellationToken, Task> decide, CancellationToken cancellationToken)
    {
        if (!await permissions.HasAsync(Permissions.Treasury.OutgoingChequesManage, cancellationToken) && !await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("Clearing or bouncing our cheques needs the 'Our cheques' permission.");
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var supplierId = await db.OutgoingCheques.Where(c => c.Id == id).Select(c => (long?)c.SupplierId).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Cheque", id);
        await locks.LockSuppliersAsync([supplierId], cancellationToken);
        var cheque = await db.OutgoingCheques.FirstAsync(c => c.Id == id, cancellationToken);
        if (cheque.Version != version) throw new ConflictException("This cheque was changed by someone else. Reload and try again.");
        await decide(cheque, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }
}
