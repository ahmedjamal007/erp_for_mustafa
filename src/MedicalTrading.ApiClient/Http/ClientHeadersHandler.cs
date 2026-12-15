using System.Net;
using System.Net.Http.Headers;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Http;
using Microsoft.Extensions.Options;

namespace MedicalTrading.ApiClient.Http;

/// <summary>Attaches the session token and client identification to every request.</summary>
internal sealed class ClientHeadersHandler(AuthSession session, IOptions<ApiClientOptions> options) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (session.AccessToken is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(ClientHeaders.Machine, options.Value.ClientMachine);
        request.Headers.TryAddWithoutValidation(ClientHeaders.AppVersion, options.Value.ClientVersion);

        var response = await base.SendAsync(request, cancellationToken);

        var isLogin = request.RequestUri?.AbsolutePath.EndsWith(ApiRoutes.Auth.Login, StringComparison.OrdinalIgnoreCase) == true;
        if (response.StatusCode == HttpStatusCode.Unauthorized && !isLogin)
            session.NotifyExpired();

        return response;
    }
}
