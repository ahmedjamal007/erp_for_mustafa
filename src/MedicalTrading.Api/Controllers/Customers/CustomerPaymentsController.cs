using MedicalTrading.Api.Security;
using MedicalTrading.Application.Customers;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Customers;

/// <summary>سداد مديونية عميل and the customers' cheques (plan 11 §5b).</summary>
public sealed class CustomerPaymentsController(ICustomerPaymentService payments, ICustomerService customers) : ApiControllerBase
{
    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.PaymentLookup)]
    public Task<IReadOnlyList<CustomerLookupDto>> Lookup([FromQuery] string? q, CancellationToken ct) => customers.LookupAsync(q, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.PaymentOptions)]
    public Task<PaymentOptionsDto> Options(CancellationToken ct) => payments.GetOptionsAsync(ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.Debt)]
    public Task<CustomerDebtDto> Debt(long id, CancellationToken ct) => payments.GetDebtAsync(id, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.Payments)]
    public Task<PagedResult<CustomerPaymentDto>> Search([FromQuery] CustomerPaymentQuery query, CancellationToken ct) => payments.SearchAsync(query, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.Payment)]
    public Task<CustomerPaymentDto> Get(long id, CancellationToken ct) => payments.GetAsync(id, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpPost(ApiRoutes.Customers.Payments)]
    public Task<CustomerPaymentDto> Create(CreateCustomerPaymentRequest request, CancellationToken ct) => payments.CreateAsync(request, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpGet(ApiRoutes.Customers.PaymentPrint)]
    public Task<VoucherPrintDto> Preview(long id, CancellationToken ct) => payments.PrintAsync(id, preview: true, ct);

    [HasPermission(Permissions.Customers.PaymentsReceive)]
    [HttpPost(ApiRoutes.Customers.PaymentPrint)]
    public Task<VoucherPrintDto> Print(long id, CancellationToken ct) => payments.PrintAsync(id, preview: false, ct);

    [HasPermission(Permissions.Treasury.IncomingChequesManage)]
    [HttpPost(ApiRoutes.Treasury.ChequeClear)]
    public Task<IncomingChequeDto> Clear(long id, ClearChequeRequest request, CancellationToken ct) => payments.ClearChequeAsync(id, request, ct);

    [HasPermission(Permissions.Treasury.IncomingChequesManage)]
    [HttpPost(ApiRoutes.Treasury.ChequeBounce)]
    public Task<IncomingChequeDto> Bounce(long id, BounceChequeRequest request, CancellationToken ct) => payments.BounceChequeAsync(id, request, ct);
}
