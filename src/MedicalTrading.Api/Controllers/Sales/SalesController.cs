using MedicalTrading.Api.Security;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Sales;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Sales;

/// <summary>The POS (plan 10): drafts and their confirmation need sales.pos; discount / price / bonus limits are checked by the service.</summary>
[HasPermission(Permissions.Sales.Pos)]
public sealed class SalesController(ISalesService sales, ICustomerService customers) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Sales.Customers)]
    public Task<IReadOnlyList<CustomerLookupDto>> Customers([FromQuery] string? q, CancellationToken ct) => customers.LookupAsync(q, ct);

    [HttpGet(ApiRoutes.Sales.Options)]
    public Task<PosOptionsDto> Options(CancellationToken ct) => sales.GetOptionsAsync(ct);

    [HttpGet(ApiRoutes.Sales.Products)]
    public Task<IReadOnlyList<PosProductDto>> Products([FromQuery] string? q, CancellationToken ct) => sales.SearchProductsAsync(q, ct);

    [HttpGet(ApiRoutes.Sales.ProductBatches)]
    public Task<IReadOnlyList<PosBatchDto>> Batches(long id, CancellationToken ct) => sales.GetBatchesAsync(id, ct);

    [HttpGet(ApiRoutes.Sales.Drafts)]
    public Task<IReadOnlyList<DraftSummaryDto>> Drafts([FromQuery] bool all, CancellationToken ct) => sales.GetDraftsAsync(all, ct);

    [HttpPost(ApiRoutes.Sales.Drafts)]
    public Task<DraftDto> CreateDraft(CancellationToken ct) => sales.CreateDraftAsync(ct);

    [HttpGet(ApiRoutes.Sales.Draft)]
    public Task<DraftDto> GetDraft(long id, CancellationToken ct) => sales.GetDraftAsync(id, ct);

    [HttpPut(ApiRoutes.Sales.Draft)]
    public Task<DraftDto> SaveDraft(long id, SaveDraftRequest request, CancellationToken ct) => sales.SaveDraftAsync(id, request, ct);

    [HttpDelete(ApiRoutes.Sales.Draft)]
    public async Task<IActionResult> DeleteDraft(long id, CancellationToken ct)
    {
        await sales.DeleteDraftAsync(id, ct);
        return NoContent();
    }

    [HttpGet(ApiRoutes.Sales.PendingDrafts)]
    public Task<IReadOnlyList<PendingInvoiceDto>> Pending(CancellationToken ct) => sales.GetPendingAsync(ct);

    [HttpPost(ApiRoutes.Sales.SavePending)]
    public async Task<IActionResult> SavePending(long id, SavePendingRequest request, CancellationToken ct)
    {
        await sales.SavePendingAsync(id, request, ct);
        return NoContent();
    }

    [HttpPost(ApiRoutes.Sales.TakePending)]
    public Task<DraftDto> TakePending(long id, CancellationToken ct) => sales.TakePendingAsync(id, ct);

    [HttpPost(ApiRoutes.Sales.ConfirmDraft)]
    public Task<SalesInvoiceDto> Confirm(long id, ConfirmDraftRequest request, CancellationToken ct) => sales.ConfirmAsync(id, request, ct);
}

/// <summary>
/// Confirmed invoices. Any signed-in user reaches these; the service shows a user their own invoices, and everyone's with
/// sales.invoices.view-all or customers.statement (the statement's "open invoice"). Reprinting needs sales.reprint.
/// </summary>
public sealed class SalesInvoicesController(ISalesService sales) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Sales.Invoices)]
    public Task<PagedResult<SalesInvoiceListItemDto>> Search([FromQuery] SalesInvoiceQuery query, CancellationToken ct) => sales.SearchInvoicesAsync(query, ct);

    [HttpGet(ApiRoutes.Sales.InvoicesToday)]
    public Task<SalesTodaySummaryDto> Today(CancellationToken ct) => sales.GetTodaySummaryAsync(ct);

    [HttpGet(ApiRoutes.Sales.Invoice)]
    public Task<SalesInvoiceDto> Get(long id, CancellationToken ct) => sales.GetInvoiceAsync(id, ct);

    /// <summary>Preview: not counted.</summary>
    [HttpGet(ApiRoutes.Sales.InvoicePrint)]
    public Task<InvoicePrintDto> Preview(long id, CancellationToken ct) => sales.PrintAsync(id, preview: true, ct);

    /// <summary>A real print or saved PDF: counted (reprints need sales.reprint).</summary>
    [HttpPost(ApiRoutes.Sales.InvoicePrint)]
    public Task<InvoicePrintDto> Print(long id, CancellationToken ct) => sales.PrintAsync(id, preview: false, ct);
}

/// <summary>Sales returns (plan 14): open an invoice for a return, save a return, list, print. Needs sales.returns.</summary>
[HasPermission(Permissions.Sales.Returns)]
public sealed class SalesReturnsController(ISalesReturnService returns) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Sales.ReturnInvoice)]
    public Task<ReturnInvoiceDto> Invoice([FromQuery] string no, CancellationToken ct) => returns.GetInvoiceForReturnAsync(no, ct);

    [HttpPost(ApiRoutes.Sales.Returns)]
    public Task<SalesReturnDto> Create(CreateSalesReturnRequest request, CancellationToken ct) => returns.CreateAsync(request, ct);

    [HttpGet(ApiRoutes.Sales.Returns)]
    public Task<PagedResult<SalesReturnListItemDto>> Search([FromQuery] SalesReturnQuery query, CancellationToken ct) => returns.SearchAsync(query, ct);

    [HttpGet(ApiRoutes.Sales.Return)]
    public Task<SalesReturnDto> Get(long id, CancellationToken ct) => returns.GetAsync(id, ct);

    /// <summary>Preview: not counted.</summary>
    [HttpGet(ApiRoutes.Sales.ReturnPrint)]
    public Task<ReturnPrintDto> Preview(long id, CancellationToken ct) => returns.PrintAsync(id, preview: true, ct);

    /// <summary>A real print or saved PDF: counted (later prints are copies).</summary>
    [HttpPost(ApiRoutes.Sales.ReturnPrint)]
    public Task<ReturnPrintDto> Print(long id, CancellationToken ct) => returns.PrintAsync(id, preview: false, ct);
}
