using MedicalTrading.Application.Identity;
using Microsoft.AspNetCore.Authorization;

namespace MedicalTrading.Api.Security;

/// <summary>
/// Protects an endpoint with a permission code:
/// <c>[HasPermission(Permissions.Users.Manage)]</c>. Several attributes = all are required.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class HasPermissionAttribute(string permission) : AuthorizeAttribute, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new PermissionRequirement(Permission)];
}

public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

internal sealed class PermissionAuthorizationHandler(IUserAccessService userAccess)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.GetUserId() is not { } userId)
            return;

        var access = await userAccess.GetAsync(userId);
        if (access is { IsActive: true } && access.Permissions.Contains(requirement.Permission))
            context.Succeed(requirement);
    }
}
