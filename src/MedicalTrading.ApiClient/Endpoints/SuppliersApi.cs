using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Suppliers, purchase invoices, supplier payments and our cheques (plan 11).</summary>
public sealed class SuppliersApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------ suppliers

    public Task<PagedResult<SupplierListItemDto>> SearchAsync(string? search, bool includeInactive, bool withBalanceOnly, bool dueOnly, int pageSize = 300,
        CancellationToken ct = default) =>
        api.GetAsync<PagedResult<SupplierListItemDto>>(ApiRoutes.Suppliers.Prefix + "?pageSize=" + pageSize.ToString(Inv)
            + "&includeInactive=" + Bool(includeInactive) + "&withBalanceOnly=" + Bool(withBalanceOnly) + "&dueOnly=" + Bool(dueOnly)
            + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim())), ct);

    public Task<SupplierDto> GetAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<SupplierDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.Supplier, id), ct);

    public Task<SupplierDto> SaveAsync(long? id, SaveSupplierRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveSupplierRequest, SupplierDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.Supplier, existing), request, ct)
        : api.PostAsync<SaveSupplierRequest, SupplierDto>(ApiRoutes.Suppliers.Prefix, request, ct);

    public Task<IReadOnlyList<SupplierLookupDto>> LookupAsync(string? q, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<SupplierLookupDto>>(ApiRoutes.Suppliers.Lookup + (string.IsNullOrWhiteSpace(q) ? "" : "?q=" + Uri.EscapeDataString(q.Trim())), ct);

    public Task<SupplierStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken ct = default) =>
        api.GetAsync<SupplierStatementDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.Statement, id) + Dates(from, to, "?"), ct);

    public Task<IReadOnlyList<PurchaseInvoiceListItemDto>> GetUnpaidInvoicesAsync(long supplierId, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PurchaseInvoiceListItemDto>>(ApiRoutes.WithId(ApiRoutes.Suppliers.UnpaidInvoices, supplierId), ct);

    public Task<SupplierImportResult> ValidateImportAsync(SupplierImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<SupplierImportRequest, SupplierImportResult>(ApiRoutes.Suppliers.ImportValidate, request, ct);

    public Task<SupplierImportResult> ImportAsync(SupplierImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<SupplierImportRequest, SupplierImportResult>(ApiRoutes.Suppliers.Import, request, ct);

    public Task<SupplierSettingsDto> GetSettingsAsync(CancellationToken ct = default) =>
        api.GetAsync<SupplierSettingsDto>(ApiRoutes.Suppliers.Settings, ct);

    public Task<SupplierSettingsDto> UpdateSettingsAsync(SupplierSettingsDto request, CancellationToken ct = default) =>
        api.PutAsync<SupplierSettingsDto, SupplierSettingsDto>(ApiRoutes.Suppliers.Settings, request, ct);

    // ------------------------------------------------------------ purchase invoices

    public Task<IReadOnlyList<PurchaseProductDto>> SearchProductsAsync(string q, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PurchaseProductDto>>(ApiRoutes.Purchases.Products + "?q=" + Uri.EscapeDataString(q.Trim()), ct);

    public Task<PurchaseRateDto> GetRateAsync(DateOnly date, CancellationToken ct = default) =>
        api.GetAsync<PurchaseRateDto>(ApiRoutes.Purchases.Rate + "?date=" + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ct);

    public Task<PagedResult<PurchaseInvoiceListItemDto>> SearchInvoicesAsync(PurchaseInvoiceQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = Paging(query) + Dates(query.From, query.To, "&");
        if (query.SupplierId is { } s) q += "&supplierId=" + s.ToString(Inv);
        if (query.Status is { } st) q += "&status=" + ((int)st).ToString(Inv);
        if (query.UnpaidOnly) q += "&unpaidOnly=true";
        return api.GetAsync<PagedResult<PurchaseInvoiceListItemDto>>(ApiRoutes.Purchases.Invoices + q, ct);
    }

    public Task<PurchaseInvoiceDto> GetInvoiceAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<PurchaseInvoiceDto>(ApiRoutes.WithId(ApiRoutes.Purchases.Invoice, id), ct);

    public Task<PurchaseInvoiceDto> SaveInvoiceAsync(long? id, SavePurchaseInvoiceRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SavePurchaseInvoiceRequest, PurchaseInvoiceDto>(ApiRoutes.WithId(ApiRoutes.Purchases.Invoice, existing), request, ct)
        : api.PostAsync<SavePurchaseInvoiceRequest, PurchaseInvoiceDto>(ApiRoutes.Purchases.Invoices, request, ct);

    public Task<PurchaseInvoiceDto> CancelInvoiceAsync(long id, CancelPurchaseInvoiceRequest request, CancellationToken ct = default) =>
        api.PostAsync<CancelPurchaseInvoiceRequest, PurchaseInvoiceDto>(ApiRoutes.WithId(ApiRoutes.Purchases.InvoiceCancel, id), request, ct);

    public Task<PurchaseAttachmentDto> AddAttachmentAsync(long invoiceId, UploadAttachmentRequest request, CancellationToken ct = default) =>
        api.PostAsync<UploadAttachmentRequest, PurchaseAttachmentDto>(ApiRoutes.WithId(ApiRoutes.Purchases.InvoiceAttachments, invoiceId), request, ct);

    public Task<AttachmentContentDto> GetAttachmentAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<AttachmentContentDto>(ApiRoutes.WithId(ApiRoutes.Purchases.Attachment, id), ct);

    public Task DeleteAttachmentAsync(long id, CancellationToken ct = default) => api.DeleteAsync(ApiRoutes.WithId(ApiRoutes.Purchases.Attachment, id), ct);

    // ------------------------------------------------------------ payments

    public Task<PagedResult<SupplierPaymentDto>> SearchPaymentsAsync(SupplierPaymentQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = Paging(query) + Dates(query.From, query.To, "&");
        if (query.SupplierId is { } s) q += "&supplierId=" + s.ToString(Inv);
        return api.GetAsync<PagedResult<SupplierPaymentDto>>(ApiRoutes.Suppliers.Payments + q, ct);
    }

    public Task<SupplierPaymentDto> GetPaymentAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<SupplierPaymentDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.Payment, id), ct);

    public Task<PaymentOptionsDto> GetPaymentOptionsAsync(CancellationToken ct = default) =>
        api.GetAsync<PaymentOptionsDto>(ApiRoutes.Suppliers.PaymentOptions, ct);

    public Task<SupplierPaymentDto> CreatePaymentAsync(CreateSupplierPaymentRequest request, CancellationToken ct = default) =>
        api.PostAsync<CreateSupplierPaymentRequest, SupplierPaymentDto>(ApiRoutes.Suppliers.Payments, request, ct);

    /// <summary>Not counted.</summary>
    public Task<VoucherPrintDto> PreviewPaymentAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<VoucherPrintDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.PaymentPrint, id), ct);

    /// <summary>A real print: counted; later ones are copies.</summary>
    public Task<VoucherPrintDto> PrintPaymentAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object, VoucherPrintDto>(ApiRoutes.WithId(ApiRoutes.Suppliers.PaymentPrint, id), new { }, ct);

    // ------------------------------------------------------------ our cheques

    public Task<PagedResult<OutgoingChequeDto>> GetChequesAsync(OutgoingChequeQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = Paging(query) + Dates(query.From, query.To, "&");
        if (query.Status is { } s) q += "&status=" + ((int)s).ToString(Inv);
        if (query.BankAccountId is { } a) q += "&bankAccountId=" + a.ToString(Inv);
        return api.GetAsync<PagedResult<OutgoingChequeDto>>(ApiRoutes.Treasury.OutgoingCheques + q, ct);
    }

    public Task<OutgoingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken ct = default) =>
        api.PostAsync<ClearChequeRequest, OutgoingChequeDto>(ApiRoutes.WithId(ApiRoutes.Treasury.OutgoingChequeClear, id), request, ct);

    public Task<OutgoingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken ct = default) =>
        api.PostAsync<BounceChequeRequest, OutgoingChequeDto>(ApiRoutes.WithId(ApiRoutes.Treasury.OutgoingChequeBounce, id), request, ct);

    // ------------------------------------------------------------ helpers

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Paging(PagedRequest query)
    {
        var q = "?page=" + query.Page.ToString(Inv) + "&pageSize=" + query.PageSize.ToString(Inv);
        return string.IsNullOrWhiteSpace(query.Search) ? q : q + "&search=" + Uri.EscapeDataString(query.Search.Trim());
    }

    private static string Dates(DateOnly? from, DateOnly? to, string first)
    {
        var parts = new List<string>();
        if (from is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (to is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        return parts.Count == 0 ? "" : first + string.Join('&', parts);
    }
}
