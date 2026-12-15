using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Infrastructure.Backup;
using MedicalTrading.Infrastructure.Identity;
using MedicalTrading.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));

        var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{DatabaseOptions.ConnectionStringName}' is not configured. " +
                "Development: run deploy/mysql/setup-database.ps1 (stores it in user-secrets). " +
                "Production: set it in appsettings.Production.json next to the API executable.");

        services.AddDbContext<AppDbContext>(options => options
            .UseMySQL(connectionString, mysql =>
            {
                mysql.MigrationsHistoryTable("__ef_migrations_history");
                mysql.CommandTimeout(60);
            })
            .AddInterceptors(new NotificationSignalInterceptor()));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<DatabaseInitializer>();
        services.AddScoped<IDbLocks, DbLocks>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton(TimeProvider.System);

        services.Configure<BackupOptions>(configuration.GetSection(BackupOptions.SectionName));
        services.AddSingleton<IBackupStore, FileBackupStore>();
        services.AddSingleton<IBackupEngine, MySqlBackupEngine>();

        return services;
    }
}
