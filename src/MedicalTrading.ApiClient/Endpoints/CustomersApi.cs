using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Customers and their accounts (plan 09).</summary>
public sealed class CustomersApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Task<PagedResult<CustomerListItemDto>> SearchAsync(string? search, bool includeInactive, bool withBalanceOnly, int pageSize = 300,
        CancellationToken ct = default) =>
        api.GetAsync<PagedResult<CustomerListItemDto>>(ApiRoutes.Customers.Prefix + "?pageSize=" + pageSize.ToString(Inv)
            + "&includeInactive=" + (includeInactive ? "true" : "false") + "&withBalanceOnly=" + (withBalanceOnly ? "true" : "false")
            + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim())), ct);

    public Task<CustomerDto> GetAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<CustomerDto>(ApiRoutes.WithId(ApiRoutes.Customers.Customer, id), ct);

    public Task<IReadOnlyList<CustomerListItemDto>> FindSameNameAsync(string name, long? exceptId, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<CustomerListItemDto>>(ApiRoutes.Customers.NameCheck + "?name=" + Uri.EscapeDataString(name.Trim())
            + (exceptId is { } e ? "&exceptId=" + e.ToString(Inv) : ""), ct);

    public Task<CustomerDto> SaveAsync(long? id, SaveCustomerRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveCustomerRequest, CustomerDto>(ApiRoutes.WithId(ApiRoutes.Customers.Customer, existing), request, ct)
        : api.PostAsync<SaveCustomerRequest, CustomerDto>(ApiRoutes.Customers.Prefix, request, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default) => api.DeleteAsync(ApiRoutes.WithId(ApiRoutes.Customers.Customer, id), ct);

    public Task<CustomerStatementDto> GetStatementAsync(long id, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var parts = new List<string>();
        if (from is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (to is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        return api.GetAsync<CustomerStatementDto>(ApiRoutes.WithId(ApiRoutes.Customers.Statement, id) + (parts.Count == 0 ? "" : "?" + string.Join('&', parts)), ct);
    }

    public Task<CustomerImportResult> ValidateImportAsync(CustomerImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<CustomerImportRequest, CustomerImportResult>(ApiRoutes.Customers.ImportValidate, request, ct);

    public Task<CustomerImportResult> ImportAsync(CustomerImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<CustomerImportRequest, CustomerImportResult>(ApiRoutes.Customers.Import, request, ct);

    public Task<IReadOnlyList<CustomerLookupDto>> LookupAsync(string q, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<CustomerLookupDto>>(ApiRoutes.Customers.Lookup + "?q=" + Uri.EscapeDataString(q.Trim()), ct);

    public Task<IReadOnlyList<OverdueCustomerDto>> GetOverdueAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<OverdueCustomerDto>>(ApiRoutes.Customers.Overdue, ct);

    public Task<CustomerSettingsDto> GetSettingsAsync(CancellationToken ct = default) =>
        api.GetAsync<CustomerSettingsDto>(ApiRoutes.Customers.Settings, ct);

    public Task<CustomerSettingsDto> UpdateSettingsAsync(CustomerSettingsDto request, CancellationToken ct = default) =>
        api.PutAsync<CustomerSettingsDto, CustomerSettingsDto>(ApiRoutes.Customers.Settings, request, ct);

    public Task<BalanceCheckDto> CheckBalancesAsync(CancellationToken ct = default) =>
        api.GetAsync<BalanceCheckDto>(ApiRoutes.Customers.BalanceCheck, ct);
}
