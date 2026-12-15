using MedicalTrading.Api.Security;
using MedicalTrading.Application.Administration;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Administration;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Administration;

/// <summary>User accounts (plan 08). Viewing: users.view; changes: users.manage.</summary>
[HasPermission(Permissions.Users.View)]
public sealed class UsersController(IUserAdminService users, IRoleAdminService roles) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Administration.UserRoleOptions)]
    public Task<IReadOnlyList<RoleOptionDto>> RoleOptions(CancellationToken ct) => roles.GetRoleOptionsAsync(ct);

    [HttpGet(ApiRoutes.Administration.Users)]
    public Task<PagedResult<UserListItemDto>> List([FromQuery] UserQuery query, CancellationToken ct) => users.GetUsersAsync(query, ct);

    [HttpGet(ApiRoutes.Administration.User)]
    public Task<UserDto> Get(long id, CancellationToken ct) => users.GetUserAsync(id, ct);

    [HasPermission(Permissions.Users.Manage)]
    [HttpPost(ApiRoutes.Administration.Users)]
    public Task<UserDto> Create(CreateUserRequest request, CancellationToken ct) => users.CreateUserAsync(request, ct);

    [HasPermission(Permissions.Users.Manage)]
    [HttpPut(ApiRoutes.Administration.User)]
    public Task<UserDto> Update(long id, UpdateUserRequest request, CancellationToken ct) => users.UpdateUserAsync(id, request, ct);

    [HasPermission(Permissions.Users.Manage)]
    [HttpPost(ApiRoutes.Administration.UserPassword)]
    public async Task<IActionResult> SetPassword(long id, SetPasswordRequest request, CancellationToken ct)
    {
        await users.SetPasswordAsync(id, request, ct);
        return NoContent();
    }

    [HasPermission(Permissions.Users.Manage)]
    [HttpPost(ApiRoutes.Administration.UserUnlock)]
    public Task<UserDto> Unlock(long id, CancellationToken ct) => users.UnlockAsync(id, ct);
}

/// <summary>Roles and permissions (plan 08). Viewing: roles.view; changes: roles.manage.</summary>
[HasPermission(Permissions.Roles.View)]
public sealed class RolesController(IRoleAdminService roles) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Administration.Roles)]
    public Task<IReadOnlyList<RoleDto>> List(CancellationToken ct) => roles.GetRolesAsync(ct);

    [HttpGet(ApiRoutes.Administration.Role)]
    public Task<RoleDto> Get(long id, CancellationToken ct) => roles.GetRoleAsync(id, ct);

    [HasPermission(Permissions.Roles.Manage)]
    [HttpPost(ApiRoutes.Administration.Roles)]
    public Task<RoleDto> Create(SaveRoleRequest request, CancellationToken ct) => roles.CreateRoleAsync(request, ct);

    [HasPermission(Permissions.Roles.Manage)]
    [HttpPut(ApiRoutes.Administration.Role)]
    public Task<RoleDto> Update(long id, SaveRoleRequest request, CancellationToken ct) => roles.UpdateRoleAsync(id, request, ct);

    [HasPermission(Permissions.Roles.Manage)]
    [HttpDelete(ApiRoutes.Administration.Role)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await roles.DeleteRoleAsync(id, ct);
        return NoContent();
    }
}

/// <summary>The audit trail (plan 08 §5), audit.view.</summary>
[HasPermission(Permissions.Audit.View)]
public sealed class AuditController(IAuditQueryService audit) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Administration.Audit)]
    public Task<PagedResult<AuditEntryDto>> Search([FromQuery] AuditQuery query, CancellationToken ct) => audit.SearchAsync(query, ct);

    [HttpGet(ApiRoutes.Administration.AuditEntityTypes)]
    public Task<IReadOnlyList<string>> EntityTypes(CancellationToken ct) => audit.GetEntityTypesAsync(ct);
}
