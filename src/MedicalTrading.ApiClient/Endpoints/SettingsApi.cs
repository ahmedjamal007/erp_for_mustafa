using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Settings;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>The company profile printed on document headers.</summary>
public sealed class CompanyApi(ApiConnection api)
{
    public Task<CompanyProfileDto> GetAsync(CancellationToken ct = default) =>
        api.GetAsync<CompanyProfileDto>(ApiRoutes.Company.Prefix, ct);

    public Task<CompanyProfileDto> UpdateAsync(UpdateCompanyProfileRequest request, CancellationToken ct = default) =>
        api.PutAsync<UpdateCompanyProfileRequest, CompanyProfileDto>(ApiRoutes.Company.Prefix, request, ct);

    /// <summary>Only call when <see cref="CompanyProfileDto.HasLogo"/> is true (otherwise the server answers 404).</summary>
    public Task<byte[]> GetLogoAsync(CancellationToken ct = default) =>
        api.GetBytesAsync(ApiRoutes.Company.Logo, ct);

    public Task<CompanyProfileDto> SetLogoAsync(byte[] content, CancellationToken ct = default) =>
        api.PutAsync<UploadCompanyLogoRequest, CompanyProfileDto>(ApiRoutes.Company.Logo, new UploadCompanyLogoRequest(content), ct);

    public Task<CompanyProfileDto> RemoveLogoAsync(CancellationToken ct = default) =>
        api.DeleteAsync<CompanyProfileDto>(ApiRoutes.Company.Logo, ct);
}

/// <summary>SDG per 1 USD.</summary>
public sealed class ExchangeRatesApi(ApiConnection api)
{
    public Task<CurrentExchangeRateDto> GetCurrentAsync(CancellationToken ct = default) =>
        api.GetAsync<CurrentExchangeRateDto>(ApiRoutes.ExchangeRates.Current, ct);

    public Task<PagedResult<ExchangeRateDto>> GetHistoryAsync(ExchangeRateQuery query, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<ExchangeRateDto>>(HistoryRoute(query), ct);

    public Task<ExchangeRateDto> SetAsync(decimal sdgPerUsd, string? notes, CancellationToken ct = default) =>
        api.PostAsync<SetExchangeRateRequest, ExchangeRateDto>(ApiRoutes.ExchangeRates.Prefix, new SetExchangeRateRequest(sdgPerUsd, notes), ct);

    public static string HistoryRoute(ExchangeRateQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string>
        {
            "page=" + query.Page.ToString(CultureInfo.InvariantCulture),
            "pageSize=" + query.PageSize.ToString(CultureInfo.InvariantCulture),
        };
        if (query.From is { } from) parts.Add("from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (query.To is { } to) parts.Add("to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return ApiRoutes.ExchangeRates.Prefix + "?" + string.Join('&', parts);
    }
}
