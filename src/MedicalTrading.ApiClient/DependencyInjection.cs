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
        services.AddTransient<NotificationsApi>();
        services.AddTransient<AdministrationApi>();
        services.AddTransient<CustomersApi>();
        services.AddTransient<SalesApi>();
        services.AddTransient<TreasuryApi>();
        services.AddTransient<SuppliersApi>();
        services.AddTransient<NotificationsHubClient>();
        return services;
    }

    private static SocketsHttpHandler CreatePrimaryHandler(ApiClientOptions options)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => IsTrusted(options, certificate, errors);
        return handler;
    }

    /// <summary>
    /// Accepts a valid certificate, or the self-signed one whose thumbprint is pinned in the settings. The thumbprint is read at
    /// validation time so a change in the settings screen applies immediately. Used by HTTP calls and the notifications socket.
    /// </summary>
    internal static bool IsTrusted(ApiClientOptions options, System.Security.Cryptography.X509Certificates.X509Certificate? certificate,
        System.Net.Security.SslPolicyErrors errors)
    {
        if (errors == System.Net.Security.SslPolicyErrors.None)
            return true;
        var pinned = options.CertificateThumbprint?.Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal);
        return !string.IsNullOrWhiteSpace(pinned) && certificate is not null
            && (string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), pinned, StringComparison.OrdinalIgnoreCase)
                || string.Equals(certificate.GetCertHashString(), pinned, StringComparison.OrdinalIgnoreCase));
    }
}
