using MedicalTrading.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MedicalTrading.Infrastructure.Persistence;

/// <summary>
/// Used only by "dotnet ef" to create migrations. No database connection is needed to add a
/// migration; "dotnet ef database update" reads MT_DESIGN_CONNECTION if set.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("MT_DESIGN_CONNECTION")
            ?? "Server=127.0.0.1;Port=3306;Database=medical_trading;User=design_time;Password=unused";
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySQL(connectionString, mysql => mysql.MigrationsHistoryTable("__ef_migrations_history"))
            .Options;
        return new AppDbContext(options, new SystemUser(), TimeProvider.System);
    }

    private sealed class SystemUser : ICurrentUser
    {
        public long? UserId => null;
        public string? UserName => "design-time";
        public string? ClientMachine => Environment.MachineName;
        public string? ClientIp => null;
    }
}
