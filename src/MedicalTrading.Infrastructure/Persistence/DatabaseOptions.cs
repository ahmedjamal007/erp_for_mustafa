namespace MedicalTrading.Infrastructure.Persistence;

/// <summary>Bound from the "Database" configuration section.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";
    public const string ConnectionStringName = "MainDatabase";

    /// <summary>
    /// Apply pending EF Core migrations when the API starts. Convenient for a single-site
    /// install; ALWAYS take a backup before deploying a version that contains new migrations.
    /// </summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

/// <summary>Bound from the "Seed" configuration section: the very first administrator account.</summary>
public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public string AdminUserName { get; set; } = "admin";
    public string AdminFullName { get; set; } = "System Administrator";
    /// <summary>If empty, a random password is generated and written to the log once.</summary>
    public string? AdminInitialPassword { get; set; }
}
