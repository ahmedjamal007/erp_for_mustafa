using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Identity;
using MedicalTrading.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Application;

public static class DependencyInjection
{
    /// <summary>Registers application services. Each module adds its registrations here.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddScoped<IUserAccessService, UserAccessService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ICompanyProfileService, CompanyProfileService>();
        services.AddScoped<IExchangeRateService, ExchangeRateService>();

        // Backup (plan 01): one coordinator and one maintenance state for the whole API process.
        services.AddSingleton<MaintenanceState>();
        services.AddSingleton<IMaintenanceState>(sp => sp.GetRequiredService<MaintenanceState>());
        services.AddSingleton<BackupCoordinator>();
        return services;
    }
}
