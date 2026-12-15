using System.Globalization;
using System.Security.Claims;
using MedicalTrading.Contracts.Security;

namespace MedicalTrading.Api.Security;

public static class ClaimsPrincipalExtensions
{
    public static long? GetUserId(this ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirstValue(AppClaimTypes.UserId), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
}
