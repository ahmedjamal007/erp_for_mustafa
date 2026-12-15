using System.ComponentModel.DataAnnotations;

namespace MedicalTrading.Api.Security;

/// <summary>Bound from the "Jwt" configuration section.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required] public string Issuer { get; set; } = "MedicalTrading.Api";
    [Required] public string Audience { get; set; } = "MedicalTrading.Clients";

    /// <summary>Secret used to sign tokens: at least 32 random characters. Never commit it.</summary>
    [Required, MinLength(32)] public string SigningKey { get; set; } = string.Empty;

    /// <summary>A working shift: users sign in once per day.</summary>
    [Range(1, 24)] public int AccessTokenHours { get; set; } = 12;
}
