using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.SystemInfo;

namespace MedicalTrading.ApiClient.Endpoints;

public sealed class SystemApi(ApiConnection api)
{
    public Task<ServerInfoDto> GetInfoAsync(CancellationToken ct = default) =>
        api.GetAsync<ServerInfoDto>(ApiRoutes.Server.Info, ct);
}
