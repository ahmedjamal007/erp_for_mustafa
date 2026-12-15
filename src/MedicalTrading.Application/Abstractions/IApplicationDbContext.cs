using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MedicalTrading.Application.Abstractions;

/// <summary>
/// The unit of work used by application services. One database and one context for all
/// modules: a sale must update stock, the customer balance and the treasury in ONE transaction.
/// Each module adds its DbSets here as it is built.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<AuditLog> AuditLogs { get; }

    // Settings
    DbSet<CompanyProfile> CompanyProfiles { get; }
    DbSet<CompanyPhone> CompanyPhones { get; }
    DbSet<CompanyLocation> CompanyLocations { get; }
    DbSet<CompanyLogo> CompanyLogos { get; }
    DbSet<ExchangeRate> ExchangeRates { get; }

    /// <summary>For explicit transactions (BeginTransactionAsync) in multi-step operations.</summary>
    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
