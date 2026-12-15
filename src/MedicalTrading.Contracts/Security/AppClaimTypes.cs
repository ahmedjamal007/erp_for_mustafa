namespace MedicalTrading.Contracts.Security;

/// <summary>Claim names inside the API access token.</summary>
public static class AppClaimTypes
{
    public const string UserId = "sub";
    public const string UserName = "name";
    public const string FullName = "full_name";
    public const string SecurityStamp = "sstamp";
}
