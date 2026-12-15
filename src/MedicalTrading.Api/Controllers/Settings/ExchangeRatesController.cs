using MedicalTrading.Api.Security;
using MedicalTrading.Application.Settings;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Settings;

/// <summary>SDG per 1 USD. The current rate is readable by every signed-in user (status bar, sales).</summary>
public sealed class ExchangeRatesController(IExchangeRateService rates) : ApiControllerBase
{
    [HttpGet(ApiRoutes.ExchangeRates.Current)]
    public Task<CurrentExchangeRateDto> Current(CancellationToken cancellationToken) =>
        rates.GetCurrentAsync(cancellationToken);

    [HasPermission(Permissions.Rates.View)]
    [HttpGet(ApiRoutes.ExchangeRates.Prefix)]
    public Task<PagedResult<ExchangeRateDto>> History([FromQuery] ExchangeRateQuery query, CancellationToken cancellationToken) =>
        rates.GetHistoryAsync(query, cancellationToken);

    [HasPermission(Permissions.Rates.Manage)]
    [HttpPost(ApiRoutes.ExchangeRates.Prefix)]
    public Task<ExchangeRateDto> Set(SetExchangeRateRequest request, CancellationToken cancellationToken) =>
        rates.SetAsync(request, cancellationToken);
}
