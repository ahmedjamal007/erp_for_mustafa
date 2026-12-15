using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Http;
using MedicalTrading.Contracts.Security;

namespace MedicalTrading.Api.Security;

/// <summary>The user and computer behind the current HTTP request (used for auditing).</summary>
internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private HttpContext? Context => accessor.HttpContext;

    public long? UserId => Context?.User.GetUserId();

    public string? UserName => Context?.User.FindFirst(AppClaimTypes.UserName)?.Value;

    public string? ClientMachine => Truncate(Context?.Request.Headers[ClientHeaders.Machine].ToString(), 100);

    public string? ClientIp => Context?.Connection.RemoteIpAddress?.ToString();

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
}
