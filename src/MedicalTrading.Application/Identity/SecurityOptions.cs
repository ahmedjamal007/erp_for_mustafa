namespace MedicalTrading.Application.Identity;

/// <summary>Bound from the "Security" section of the API configuration.</summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public int MaxFailedAccessAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int MinPasswordLength { get; set; } = 8;
    /// <summary>How long permission/active-status lookups are cached per user.</summary>
    public int AccessCacheSeconds { get; set; } = 30;
}
