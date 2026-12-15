using MedicalTrading.Api.Security;
using MedicalTrading.Application.Customers;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Customers;

/// <summary>Customers and their accounts (plan 09). Viewing: customers.view; changes: customers.manage; statement: customers.statement.</summary>
[HasPermission(Permissions.Customers.View)]
public sealed class CustomersController(ICustomerService customers) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Customers.Prefix)]
    public Task<PagedResult<CustomerListItemDto>> Search([FromQuery] CustomerQuery query, CancellationToken ct) => customers.SearchAsync(query, ct);

    [HttpGet(ApiRoutes.Customers.Customer)]
    public Task<CustomerDto> Get(long id, CancellationToken ct) => customers.GetAsync(id, ct);

    [HttpGet(ApiRoutes.Customers.NameCheck)]
    public Task<IReadOnlyList<CustomerListItemDto>> NameCheck([FromQuery] string name, [FromQuery] long? exceptId, CancellationToken ct) =>
        customers.FindSameNameAsync(name, exceptId, ct);

    [HasPermission(Permissions.Customers.Manage)]
    [HttpPost(ApiRoutes.Customers.Prefix)]
    public Task<CustomerDto> Create(SaveCustomerRequest request, CancellationToken ct) => customers.CreateAsync(request, ct);

    [HasPermission(Permissions.Customers.Manage)]
    [HttpPut(ApiRoutes.Customers.Customer)]
    public Task<CustomerDto> Update(long id, SaveCustomerRequest request, CancellationToken ct) => customers.UpdateAsync(id, request, ct);

    /// <summary>Administrators only, and only a customer without transactions (plan 09 C5).</summary>
    [HasPermission(Permissions.Customers.Manage)]
    [HttpDelete(ApiRoutes.Customers.Customer)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await customers.DeleteAsync(id, ct);
        return NoContent();
    }

    [HasPermission(Permissions.Customers.Statement)]
    [HttpGet(ApiRoutes.Customers.Statement)]
    public Task<CustomerStatementDto> Statement(long id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        customers.GetStatementAsync(id, from, to, ct);

    [HasPermission(Permissions.Customers.Manage)]
    [HttpPost(ApiRoutes.Customers.ImportValidate)]
    public Task<CustomerImportResult> ValidateImport(CustomerImportRequest request, CancellationToken ct) => customers.ValidateImportAsync(request.Rows, ct);

    [HasPermission(Permissions.Customers.Manage)]
    [HttpPost(ApiRoutes.Customers.Import)]
    public Task<CustomerImportResult> Import(CustomerImportRequest request, CancellationToken ct) => customers.ImportAsync(request, ct);

    /// <summary>Autocomplete of the customer transactions screen (plan 09 §8).</summary>
    [HasPermission(Permissions.Customers.Statement)]
    [HttpGet(ApiRoutes.Customers.Lookup)]
    public Task<IReadOnlyList<CustomerLookupDto>> Lookup([FromQuery] string? q, CancellationToken ct) => customers.LookupAsync(q, ct);

    [HttpGet(ApiRoutes.Customers.Overdue)]
    public Task<IReadOnlyList<OverdueCustomerDto>> Overdue(CancellationToken ct) => customers.GetOverdueAsync(ct);

    /// <summary>Administrators: cached balance = Σ ledger for every customer.</summary>
    [HttpGet(ApiRoutes.Customers.BalanceCheck)]
    public Task<BalanceCheckDto> BalanceCheck(CancellationToken ct) => customers.CheckBalancesAsync(ct);
}

/// <summary>Settings → Customers: the debt alert days (plan 09 §8). Same permission as the other settings.</summary>
[HasPermission(Permissions.Administration.Settings)]
public sealed class CustomerSettingsController(ICustomerService customers) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Customers.Settings)]
    public Task<CustomerSettingsDto> Get(CancellationToken ct) => customers.GetSettingsAsync(ct);

    [HttpPut(ApiRoutes.Customers.Settings)]
    public Task<CustomerSettingsDto> Update(CustomerSettingsDto request, CancellationToken ct) => customers.UpdateSettingsAsync(request, ct);
}
