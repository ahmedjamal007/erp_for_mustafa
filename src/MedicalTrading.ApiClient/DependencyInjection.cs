using System.Security.Cryptography;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MedicalTrading.ApiClient;

public static class DependencyInjection
{
    public static IServiceCollection AddMedicalTradingApiClient(this IServiceCollection services, Action<ApiClientOptions> configure)
    {
        services.Configure(configure);
        services.AddSingleton<AuthSession>();
        services.AddSingleton(sp => new ApiEndpoint(sp.GetRequiredService<IOptions<ApiClientOptions>>().Value.BaseUrl));
        services.AddTransient<ClientHeadersHandler>();

        services.AddHttpClient<ApiConnection>((sp, http) =>
            {
                http.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<ApiClientOptions>>().Value.TimeoutSeconds);
            })
            .ConfigurePrimaryHttpMessageHandler(sp => CreatePrimaryHandler(sp.GetRequiredService<IOptions<ApiClientOptions>>().Value))
            .AddHttpMessageHandler<ClientHeadersHandler>();

        // One class per API area; each module adds its own (InventoryApi, SalesApi, ...).
        services.AddTransient<AuthApi>();
        services.AddTransient<SystemApi>();
        services.AddTransient<CompanyApi>();
        services.AddTransient<ExchangeRatesApi>();
        services.AddTransient<BackupApi>();
        services.AddTransient<InventoryApi>();
        return services;
    }

    private static SocketsHttpHandler CreatePrimaryHandler(ApiClientOptions options)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        // Read the pinned thumbprint at validation time so a change in the settings screen applies immediately.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (errors == System.Net.Security.SslPolicyErrors.None)
                return true;
            var pinned = options.CertificateThumbprint?.Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal);
            return !string.IsNullOrWhiteSpace(pinned) && certificate is not null
                && (string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), pinned, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(certificate.GetCertHashString(), pinned, StringComparison.OrdinalIgnoreCase));
        };
        return handler;
    }
}
