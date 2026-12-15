using System.Globalization;
using System.Security.Claims;
using System.Text;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace MedicalTrading.Api.Security;

/// <summary>
/// Issues signed access tokens. Tokens carry identity only (id, name, security stamp);
/// permissions are looked up per request, so access changes apply immediately.
/// </summary>
internal sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    private static readonly JsonWebTokenHandler Handler = new();

    public (string Token, DateTime ExpiresAtUtc) CreateAccessToken(User user)
    {
        var jwt = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddHours(jwt.AccessTokenHours);

        var token = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(AppClaimTypes.UserId, user.Id.ToString(CultureInfo.InvariantCulture)),
                new Claim(AppClaimTypes.UserName, user.UserName),
                new Claim(AppClaimTypes.FullName, user.FullName),
                new Claim(AppClaimTypes.SecurityStamp, user.SecurityStamp),
            ]),
            SigningCredentials = new SigningCredentials(CreateKey(jwt.SigningKey), SecurityAlgorithms.HmacSha256),
        });

        return (token, expires);
    }

    public static SymmetricSecurityKey CreateKey(string signingKey) => new(Encoding.UTF8.GetBytes(signingKey));
}
