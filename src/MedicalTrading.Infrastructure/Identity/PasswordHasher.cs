using MedicalTrading.Application.Abstractions;
using AspNetHasher = Microsoft.AspNetCore.Identity.PasswordHasher<object>;
using AspNetResult = Microsoft.AspNetCore.Identity.PasswordVerificationResult;

namespace MedicalTrading.Infrastructure.Identity;

/// <summary>
/// ASP.NET Core Identity's hasher: PBKDF2-HMAC-SHA512, 100,000 iterations, random salt.
/// Battle-tested; we never write our own cryptography.
/// </summary>
internal sealed class PasswordHasher : IPasswordHasher
{
    private static readonly AspNetHasher Hasher = new();
    private static readonly object User = new();

    public string Hash(string password) => Hasher.HashPassword(User, password);

    public PasswordCheck Verify(string hashedPassword, string providedPassword)
    {
        if (string.IsNullOrEmpty(hashedPassword))
            return PasswordCheck.Failed;
        try
        {
            return Hasher.VerifyHashedPassword(User, hashedPassword, providedPassword) switch
            {
                AspNetResult.Success => PasswordCheck.Success,
                AspNetResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
                _ => PasswordCheck.Failed,
            };
        }
        catch (FormatException)
        {
            return PasswordCheck.Failed;
        }
    }
}
