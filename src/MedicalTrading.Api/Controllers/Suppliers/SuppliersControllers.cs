using MedicalTrading.Api.Security;
using MedicalTrading.Application.Suppliers;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Treasury;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Suppliers;

/// <summary>Suppliers and their accounts (plan 11). Viewing: suppliers.view; changes: suppliers.manage; statement: suppliers.statement.</summary>
[HasPermission(Permissions.Suppliers.View)]
public sealed class SuppliersController(ISupplierService suppliers, IPurchaseService purchases) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Suppliers.Prefix)]
    public Task<PagedResult<SupplierListItemDto>> Search([FromQuery] SupplierQuery query, CancellationToken ct) => suppliers.SearchAsync(query, ct);

    [HttpGet(ApiRoutes.Suppliers.Supplier)]
    public Task<SupplierDto> Get(long id, CancellationToken ct) => suppliers.GetAsync(id, ct);

    [HasPermission(Permissions.Suppliers.Manage)]
    [HttpPost(ApiRoutes.Suppliers.Prefix)]
    public Task<SupplierDto> Create(SaveSupplierRequest request, CancellationToken ct) => suppliers.CreateAsync(request, ct);

    [HasPermission(Permissions.Suppliers.Manage)]
    [HttpPut(ApiRoutes.Suppliers.Supplier)]
    public Task<SupplierDto> Update(long id, SaveSupplierRequest request, CancellationToken ct) => suppliers.UpdateAsync(id, request, ct);

    [HttpGet(ApiRoutes.Suppliers.Lookup)]
    public Task<IReadOnlyList<SupplierLookupDto>> Lookup([FromQuery] string? q, CancellationToken ct) => suppliers.LookupAsync(q, ct);

    [HasPermission(Permissions.Suppliers.Statement)]
    [HttpGet(ApiRoutes.Suppliers.Statement)]
    public Task<SupplierStatementDto> Statement(long id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        suppliers.GetStatementAsync(id, from, to, ct);

    /// <summary>The supplier's unpaid invoices, oldest due date first (payment screen).</summary>
    [HttpGet(ApiRoutes.Suppliers.UnpaidInvoices)]
    public async Task<IReadOnlyList<PurchaseInvoiceListItemDto>> UnpaidInvoices(long id, CancellationToken ct) =>
        (await purchases.SearchAsync(new PurchaseInvoiceQuery { SupplierId = id, UnpaidOnly = true, PageSize = PagedRequest.MaxPageSize }, ct)).Items;

    [HasPermission(Permissions.Suppliers.Manage)]
    [HttpPost(ApiRoutes.Suppliers.ImportValidate)]
    public Task<SupplierImportResult> ValidateImport(SupplierImportRequest request, CancellationToken ct) => suppliers.ValidateImportAsync(request.Rows, ct);

    [HasPermission(Permissions.Suppliers.Manage)]
    [HttpPost(ApiRoutes.Suppliers.Import)]
    public Task<SupplierImportResult> Import(SupplierImportRequest request, CancellationToken ct) => suppliers.ImportAsync(request, ct);

    [HttpGet(ApiRoutes.Suppliers.Settings)]
    public Task<SupplierSettingsDto> Settings(CancellationToken ct) => suppliers.GetSettingsAsync(ct);

    [HasPermission(Permissions.Administration.Settings)]
    [HttpPut(ApiRoutes.Suppliers.Settings)]
    public Task<SupplierSettingsDto> UpdateSettings(SupplierSettingsDto request, CancellationToken ct) => suppliers.UpdateSettingsAsync(request, ct);
}

/// <summary>Purchase invoices and their attachments (plan 11 §4).</summary>
[HasPermission(Permissions.Suppliers.View)]
public sealed class PurchasesController(IPurchaseService purchases) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Purchases.Invoices)]
    public Task<PagedResult<PurchaseInvoiceListItemDto>> Search([FromQuery] PurchaseInvoiceQuery query, CancellationToken ct) => purchases.SearchAsync(query, ct);

    [HttpGet(ApiRoutes.Purchases.Invoice)]
    public Task<PurchaseInvoiceDto> Get(long id, CancellationToken ct) => purchases.GetAsync(id, ct);

    [HasPermission(Permissions.Purchases.InvoicesCreate)]
    [HttpGet(ApiRoutes.Purchases.Products)]
    public Task<IReadOnlyList<PurchaseProductDto>> Products([FromQuery] string? q, CancellationToken ct) => purchases.SearchProductsAsync(q, ct);

    [HttpGet(ApiRoutes.Purchases.Rate)]
    public Task<PurchaseRateDto> Rate([FromQuery] DateOnly date, CancellationToken ct) => purchases.GetRateAsync(date, ct);

    [HasPermission(Permissions.Purchases.InvoicesCreate)]
    [HttpPost(ApiRoutes.Purchases.Invoices)]
    public Task<PurchaseInvoiceDto> Create(SavePurchaseInvoiceRequest request, CancellationToken ct) => purchases.CreateAsync(request, ct);

    [HasPermission(Permissions.Purchases.InvoicesEdit)]
    [HttpPut(ApiRoutes.Purchases.Invoice)]
    public Task<PurchaseInvoiceDto> Update(long id, SavePurchaseInvoiceRequest request, CancellationToken ct) => purchases.UpdateAsync(id, request, ct);

    [HasPermission(Permissions.Purchases.InvoicesEdit)]
    [HttpPost(ApiRoutes.Purchases.InvoiceCancel)]
    public Task<PurchaseInvoiceDto> Cancel(long id, CancelPurchaseInvoiceRequest request, CancellationToken ct) => purchases.CancelAsync(id, request, ct);

    /// <summary>P8: attachments can be added or removed at any time by those who enter invoices.</summary>
    [HasPermission(Permissions.Purchases.InvoicesCreate)]
    [HttpPost(ApiRoutes.Purchases.InvoiceAttachments)]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public Task<PurchaseAttachmentDto> AddAttachment(long id, UploadAttachmentRequest request, CancellationToken ct) =>
        purchases.AddAttachmentAsync(id, request, ct);

    [HttpGet(ApiRoutes.Purchases.Attachment)]
    public Task<AttachmentContentDto> Attachment(long id, CancellationToken ct) => purchases.GetAttachmentAsync(id, ct);

    [HasPermission(Permissions.Purchases.InvoicesCreate)]
    [HttpDelete(ApiRoutes.Purchases.Attachment)]
    public async Task<IActionResult> DeleteAttachment(long id, CancellationToken ct)
    {
        await purchases.DeleteAttachmentAsync(id, ct);
        return NoContent();
    }
}

/// <summary>سداد للموردين and our own cheques (plan 11 §5).</summary>
public sealed class SupplierPaymentsController(ISupplierPaymentService payments) : ApiControllerBase
{
    [HasPermission(Permissions.Suppliers.View)]
    [HttpGet(ApiRoutes.Suppliers.Payments)]
    public Task<PagedResult<SupplierPaymentDto>> Search([FromQuery] SupplierPaymentQuery query, CancellationToken ct) => payments.SearchAsync(query, ct);

    [HasPermission(Permissions.Suppliers.View)]
    [HttpGet(ApiRoutes.Suppliers.Payment)]
    public Task<SupplierPaymentDto> Get(long id, CancellationToken ct) => payments.GetAsync(id, ct);

    /// <summary>Accounts, banks, rate and cash box for the payment rows (also used by the purchase invoice screen).</summary>
    [HasPermission(Permissions.Suppliers.Pay)]
    [HttpGet(ApiRoutes.Suppliers.PaymentOptions)]
    public Task<PaymentOptionsDto> Options(CancellationToken ct) => payments.GetOptionsAsync(ct);

    [HasPermission(Permissions.Suppliers.Pay)]
    [HttpPost(ApiRoutes.Suppliers.Payments)]
    public Task<SupplierPaymentDto> Create(CreateSupplierPaymentRequest request, CancellationToken ct) => payments.CreateAsync(request, ct);

    [HasPermission(Permissions.Suppliers.Pay)]
    [HttpGet(ApiRoutes.Suppliers.PaymentPrint)]
    public Task<VoucherPrintDto> Preview(long id, CancellationToken ct) => payments.PrintAsync(id, preview: true, ct);

    [HasPermission(Permissions.Suppliers.Pay)]
    [HttpPost(ApiRoutes.Suppliers.PaymentPrint)]
    public Task<VoucherPrintDto> Print(long id, CancellationToken ct) => payments.PrintAsync(id, preview: false, ct);

    [HasPermission(Permissions.Treasury.View)]
    [HttpGet(ApiRoutes.Treasury.OutgoingCheques)]
    public Task<PagedResult<OutgoingChequeDto>> Cheques([FromQuery] OutgoingChequeQuery query, CancellationToken ct) => payments.SearchChequesAsync(query, ct);

    [HasPermission(Permissions.Treasury.OutgoingChequesManage)]
    [HttpPost(ApiRoutes.Treasury.OutgoingChequeClear)]
    public Task<OutgoingChequeDto> Clear(long id, ClearChequeRequest request, CancellationToken ct) => payments.ClearChequeAsync(id, request, ct);

    [HasPermission(Permissions.Treasury.OutgoingChequesManage)]
    [HttpPost(ApiRoutes.Treasury.OutgoingChequeBounce)]
    public Task<OutgoingChequeDto> Bounce(long id, BounceChequeRequest request, CancellationToken ct) => payments.BounceChequeAsync(id, request, ct);
}
