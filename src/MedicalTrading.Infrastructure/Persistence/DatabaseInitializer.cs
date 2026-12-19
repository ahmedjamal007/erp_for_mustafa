using System.Security.Cryptography;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Infrastructure.Persistence;

/// <summary>Runs at API start-up: applies migrations and creates the essential seed data.</summary>
public sealed class DatabaseInitializer(
    AppDbContext db,
    IPasswordHasher passwordHasher,
    IOptions<DatabaseOptions> databaseOptions,
    IOptions<SeedOptions> seedOptions,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (databaseOptions.Value.ApplyMigrationsOnStartup && db.Database.IsRelational())
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0)
            {
                logger.LogInformation("Applying {Count} database migration(s): {Migrations}", pending.Count, pending);
                await db.Database.MigrateAsync(cancellationToken);
            }
        }

        var adminRole = await EnsureAdministratorRoleAsync(cancellationToken);
        await EnsureFirstAdministratorAsync(adminRole, cancellationToken);
        await EnsureCompanyProfileAsync(cancellationToken);
        await EnsureInventorySettingsAsync(cancellationToken);
        await EnsureCustomerSettingsAsync(cancellationToken);
        await EnsureCashBoxAndCashCustomerAsync(cancellationToken);
    }

    /// <summary>Plan 10: the main (SDG) cash box, plan 12 §3b: the USD cash box, and the built-in walk-in customer «عميل نقدي».</summary>
    private async Task EnsureCashBoxAndCashCustomerAsync(CancellationToken cancellationToken)
    {
        if (!await db.CashBoxes.AnyAsync(b => b.Id == MedicalTrading.Domain.Treasury.CashBox.MainId, cancellationToken))
            db.CashBoxes.Add(new MedicalTrading.Domain.Treasury.CashBox { Id = MedicalTrading.Domain.Treasury.CashBox.MainId, Name = "الخزينة الرئيسية" });
        if (!await db.CashBoxes.AnyAsync(b => b.Id == MedicalTrading.Domain.Treasury.CashBox.UsdId, cancellationToken))
            db.CashBoxes.Add(new MedicalTrading.Domain.Treasury.CashBox
            {
                Id = MedicalTrading.Domain.Treasury.CashBox.UsdId, Name = "خزينة الدولار", Currency = MedicalTrading.Domain.Treasury.Currency.Usd,
            });
        if (!await db.Customers.AnyAsync(c => c.IsCashCustomer, cancellationToken))
            db.Customers.Add(new MedicalTrading.Domain.Customers.Customer { Code = "C000000", Name = "عميل نقدي", IsCashCustomer = true });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureCustomerSettingsAsync(CancellationToken cancellationToken)
    {
        if (await db.CustomerSettings.AnyAsync(s => s.Id == MedicalTrading.Domain.Customers.CustomerSettings.SingletonId, cancellationToken))
            return;
        db.CustomerSettings.Add(new MedicalTrading.Domain.Customers.CustomerSettings { Id = MedicalTrading.Domain.Customers.CustomerSettings.SingletonId });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureInventorySettingsAsync(CancellationToken cancellationToken)
    {
        if (await db.InventorySettings.AnyAsync(s => s.Id == InventorySettings.SingletonId, cancellationToken))
            return;
        db.InventorySettings.Add(new InventorySettings { Id = InventorySettings.SingletonId });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The single company profile row; empty until an administrator fills it in.</summary>
    private async Task EnsureCompanyProfileAsync(CancellationToken cancellationToken)
    {
        if (await db.CompanyProfiles.AnyAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken))
            return;
        db.CompanyProfiles.Add(new CompanyProfile { Id = CompanyProfile.SingletonId });
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Created the empty company profile");
    }

    private async Task<Role> EnsureAdministratorRoleAsync(CancellationToken cancellationToken)
    {
        var normalized = SystemRoles.Administrator.ToUpperInvariant();
        var role = await db.Roles.FirstOrDefaultAsync(r => r.NormalizedName == normalized, cancellationToken);
        if (role is not null)
            return role;

        role = new Role
        {
            Name = SystemRoles.Administrator,
            NormalizedName = normalized,
            Description = "Full access to every module. Cannot be deleted.",
            IsSystem = true,
        };
        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Created system role {Role}", role.Name);
        return role;
    }

    private async Task EnsureFirstAdministratorAsync(Role adminRole, CancellationToken cancellationToken)
    {
        if (await db.Users.IgnoreQueryFilters().AnyAsync(cancellationToken))
            return;

        var seed = seedOptions.Value;
        var password = seed.AdminInitialPassword;
        var generated = string.IsNullOrWhiteSpace(password);
        if (generated)
            password = GeneratePassword();

        var admin = new User
        {
            UserName = seed.AdminUserName,
            NormalizedUserName = PasswordPolicy.NormalizeUserName(seed.AdminUserName),
            FullName = seed.AdminFullName,
            PasswordHash = passwordHasher.Hash(password!),
            MustChangePassword = true,
        };
        admin.UserRoles.Add(new UserRole { User = admin, Role = adminRole });
        db.Users.Add(admin);
        await db.SaveChangesAsync(cancellationToken);

        if (generated)
            logger.LogWarning(
                "FIRST RUN: created administrator '{UserName}' with generated password '{Password}'. " +
                "Sign in and change it immediately.", admin.UserName, password);
        else
            logger.LogWarning(
                "FIRST RUN: created administrator '{UserName}' with the configured initial password. " +
                "The password must be changed at first sign-in.", admin.UserName);
    }

    private static string GeneratePassword()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        return RandomNumberGenerator.GetString(letters, 10) + RandomNumberGenerator.GetString(digits, 4);
    }
}
