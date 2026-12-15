using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Administration;
using MedicalTrading.Contracts.Common;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Users, roles and the audit log (plan 08).</summary>
public sealed class AdministrationApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Task<PagedResult<UserListItemDto>> GetUsersAsync(string? search, bool includeInactive, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<UserListItemDto>>(ApiRoutes.Administration.Users + "?pageSize=500&includeInactive=" + (includeInactive ? "true" : "false")
            + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim())), ct);

    public Task<UserDto> GetUserAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<UserDto>(ApiRoutes.WithId(ApiRoutes.Administration.User, id), ct);

    public Task<UserDto> CreateUserAsync(CreateUserRequest request, CancellationToken ct = default) =>
        api.PostAsync<CreateUserRequest, UserDto>(ApiRoutes.Administration.Users, request, ct);

    public Task<UserDto> UpdateUserAsync(long id, UpdateUserRequest request, CancellationToken ct = default) =>
        api.PutAsync<UpdateUserRequest, UserDto>(ApiRoutes.WithId(ApiRoutes.Administration.User, id), request, ct);

    public Task SetPasswordAsync(long id, SetPasswordRequest request, CancellationToken ct = default) =>
        api.PostAsync(ApiRoutes.WithId(ApiRoutes.Administration.UserPassword, id), request, ct);

    public Task<UserDto> UnlockAsync(long id, CancellationToken ct = default) =>
        api.PostAsync<object, UserDto>(ApiRoutes.WithId(ApiRoutes.Administration.UserUnlock, id), new { }, ct);

    public Task<IReadOnlyList<RoleOptionDto>> GetRoleOptionsAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<RoleOptionDto>>(ApiRoutes.Administration.UserRoleOptions, ct);

    public Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<RoleDto>>(ApiRoutes.Administration.Roles, ct);

    public Task<RoleDto> SaveRoleAsync(long? id, SaveRoleRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveRoleRequest, RoleDto>(ApiRoutes.WithId(ApiRoutes.Administration.Role, existing), request, ct)
        : api.PostAsync<SaveRoleRequest, RoleDto>(ApiRoutes.Administration.Roles, request, ct);

    public Task DeleteRoleAsync(long id, CancellationToken ct = default) =>
        api.DeleteAsync(ApiRoutes.WithId(ApiRoutes.Administration.Role, id), ct);

    public Task<PagedResult<AuditEntryDto>> SearchAuditAsync(AuditQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string> { "page=" + query.Page.ToString(Inv), "pageSize=" + query.PageSize.ToString(Inv) };
        if (query.From is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (query.To is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        if (query.UserId is { } u) parts.Add("userId=" + u.ToString(Inv));
        if (query.Action is { } a) parts.Add("action=" + a);
        if (!string.IsNullOrWhiteSpace(query.EntityType)) parts.Add("entityType=" + Uri.EscapeDataString(query.EntityType));
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        return api.GetAsync<PagedResult<AuditEntryDto>>(ApiRoutes.Administration.Audit + "?" + string.Join('&', parts), ct);
    }

    public Task<IReadOnlyList<string>> GetAuditEntityTypesAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<string>>(ApiRoutes.Administration.AuditEntityTypes, ct);
}
