using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Sales;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>The POS and sales invoices (plan 10).</summary>
public sealed class SalesApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Task<PosOptionsDto> GetOptionsAsync(CancellationToken ct = default) => api.GetAsync<PosOptionsDto>(ApiRoutes.Sales.Options, ct);

    public Task<IReadOnlyList<CustomerLookupDto>> LookupCustomersAsync(string q, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<CustomerLookupDto>>(ApiRoutes.Sales.Customers + "?q=" + Uri.EscapeDataString(q.Trim()), ct);

    public Task<IReadOnlyList<PosProductDto>> SearchProductsAsync(string q, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PosProductDto>>(ApiRoutes.Sales.Products + "?q=" + Uri.EscapeDataString(q.Trim()), ct);

    public Task<IReadOnlyList<PosBatchDto>> GetBatchesAsync(long productId, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PosBatchDto>>(ApiRoutes.WithId(ApiRoutes.Sales.ProductBatches, productId), ct);

    public Task<IReadOnlyList<DraftSummaryDto>> GetDraftsAsync(bool all = false, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<DraftSummaryDto>>(ApiRoutes.Sales.Drafts + (all ? "?all=true" : ""), ct);

    public Task<DraftDto> CreateDraftAsync(CancellationToken ct = default) =>
        api.PostAsync<object, DraftDto>(ApiRoutes.Sales.Drafts, new { }, ct);

    public Task<DraftDto> GetDraftAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<DraftDto>(ApiRoutes.WithId(ApiRoutes.Sales.Draft, id), ct);

    public Task<DraftDto> SaveDraftAsync(long id, SaveDraftRequest request, CancellationToken ct = default) =>
        api.PutAsync<SaveDraftRequest, DraftDto>(ApiRoutes.WithId(ApiRoutes.Sales.Draft, id), request, ct);

    public Task DeleteDraftAsync(long id, CancellationToken ct = default) => api.DeleteAsync(ApiRoutes.WithId(ApiRoutes.Sales.Draft, id), ct);

    public Task<IReadOnlyList<PendingInvoiceDto>> GetPendingAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PendingInvoiceDto>>(ApiRoutes.Sales.PendingDrafts, ct);

    public Task SavePendingAsync(long id, SavePendingRequest request, CancellationToken ct = default) =>
        api.PostAsync(ApiRoutes.WithId(ApiRoutes.Sales.SavePending, id), request, ct);

    public Task<DraftDto> TakePendingAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object, DraftDto>(ApiRoutes.WithId(ApiRoutes.Sales.TakePending, id), new { }, ct);

    public Task<SalesInvoiceDto> ConfirmAsync(long id, ConfirmDraftRequest request, CancellationToken ct = default) =>
        api.PostAsync<ConfirmDraftRequest, SalesInvoiceDto>(ApiRoutes.WithId(ApiRoutes.Sales.ConfirmDraft, id), request, ct);

    public Task<SalesTodaySummaryDto> GetTodaySummaryAsync(CancellationToken ct = default) =>
        api.GetAsync<SalesTodaySummaryDto>(ApiRoutes.Sales.InvoicesToday, ct);

    public Task<PagedResult<SalesInvoiceListItemDto>> SearchInvoicesAsync(SalesInvoiceQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string> { "page=" + query.Page.ToString(Inv), "pageSize=" + query.PageSize.ToString(Inv) };
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        if (query.From is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (query.To is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        if (query.CustomerId is { } c) parts.Add("customerId=" + c.ToString(Inv));
        return api.GetAsync<PagedResult<SalesInvoiceListItemDto>>(ApiRoutes.Sales.Invoices + "?" + string.Join('&', parts), ct);
    }

    public Task<SalesInvoiceDto> GetInvoiceAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<SalesInvoiceDto>(ApiRoutes.WithId(ApiRoutes.Sales.Invoice, id), ct);

    /// <summary>What the next print will look like (not counted).</summary>
    public Task<InvoicePrintDto> PreviewAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<InvoicePrintDto>(ApiRoutes.WithId(ApiRoutes.Sales.InvoicePrint, id), ct);

    /// <summary>Counts a print: call it only when actually printing or saving the PDF.</summary>
    public Task<InvoicePrintDto> PrintAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object, InvoicePrintDto>(ApiRoutes.WithId(ApiRoutes.Sales.InvoicePrint, id), new { }, ct);

    // ------------------------------------------------------------ returns (plan 14)

    public Task<ReturnInvoiceDto> GetInvoiceForReturnAsync(string invoiceNo, CancellationToken ct = default) =>
        api.GetAsync<ReturnInvoiceDto>(ApiRoutes.Sales.ReturnInvoice + "?no=" + Uri.EscapeDataString(invoiceNo.Trim()), ct);

    public Task<SalesReturnDto> CreateReturnAsync(CreateSalesReturnRequest request, CancellationToken ct = default) =>
        api.PostAsync<CreateSalesReturnRequest, SalesReturnDto>(ApiRoutes.Sales.Returns, request, ct);

    public Task<PagedResult<SalesReturnListItemDto>> SearchReturnsAsync(SalesReturnQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string> { "page=" + query.Page.ToString(Inv), "pageSize=" + query.PageSize.ToString(Inv) };
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        if (query.From is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (query.To is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        return api.GetAsync<PagedResult<SalesReturnListItemDto>>(ApiRoutes.Sales.Returns + "?" + string.Join('&', parts), ct);
    }

    public Task<SalesReturnDto> GetReturnAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<SalesReturnDto>(ApiRoutes.WithId(ApiRoutes.Sales.Return, id), ct);

    public Task<ReturnPrintDto> PreviewReturnAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<ReturnPrintDto>(ApiRoutes.WithId(ApiRoutes.Sales.ReturnPrint, id), ct);

    public Task<ReturnPrintDto> PrintReturnAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object, ReturnPrintDto>(ApiRoutes.WithId(ApiRoutes.Sales.ReturnPrint, id), new { }, ct);
}
