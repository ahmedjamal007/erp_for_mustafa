using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Security;

namespace MedicalTrading.Application.Identity;

internal sealed class PermissionChecker(ICurrentUser user, IUserAccessService access) : IPermissionChecker
{
    public async Task<bool> HasAsync(string permission, CancellationToken cancellationToken = default) =>
        user.UserId is { } id && await access.GetAsync(id, cancellationToken) is { IsActive: true } a && a.Permissions.Contains(permission);

    public async Task<bool> IsAdministratorAsync(CancellationToken cancellationToken = default) =>
        user.UserId is { } id && await access.GetAsync(id, cancellationToken) is { IsActive: true } a && a.Roles.Contains(SystemRoles.Administrator);
}
