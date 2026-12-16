using System.Globalization;
using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Administration;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Administration;

public interface IRoleAdminService
{
    Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RoleOptionDto>> GetRoleOptionsAsync(CancellationToken cancellationToken = default);
    Task<RoleDto> GetRoleAsync(long id, CancellationToken cancellationToken = default);
    Task<RoleDto> CreateRoleAsync(SaveRoleRequest request, CancellationToken cancellationToken = default);
    Task<RoleDto> UpdateRoleAsync(long id, SaveRoleRequest request, CancellationToken cancellationToken = default);
    Task DeleteRoleAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>Roles and their permissions (plan 08 §4). The Administrator role is fixed; a role in use cannot be deleted.</summary>
internal sealed class RoleAdminService(IApplicationDbContext db, IUserAccessService access, ICurrentUser currentUser, TimeProvider clock)
    : IRoleAdminService
{
    public const int NameMaxLength = 64;
    public const int DescriptionMaxLength = 500;

    public async Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken cancellationToken = default)
    {
        var roles = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new
            {
                r.Id, r.Name, r.Description, r.IsSystem, r.Version, r.MaxDiscountPercent,
                Permissions = r.Permissions.Select(p => p.Permission).ToList(),
                Users = r.UserRoles.Count,
            })
            .ToListAsync(cancellationToken);
        return [.. roles.Select(r => Complete(new RoleDto(r.Id, r.Name, r.Description, r.IsSystem,
            [.. r.Permissions.Order(StringComparer.Ordinal)], r.Users, r.Version, r.IsSystem ? 100 : r.MaxDiscountPercent)))];
    }

    public async Task<IReadOnlyList<RoleOptionDto>> GetRoleOptionsAsync(CancellationToken cancellationToken = default) =>
        await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new RoleOptionDto(r.Id, r.Name, r.Description)).ToListAsync(cancellationToken);

    public async Task<RoleDto> GetRoleAsync(long id, CancellationToken cancellationToken = default) =>
        (await GetRolesAsync(cancellationToken)).FirstOrDefault(r => r.Id == id) ?? throw new NotFoundException("Role", id);

    public async Task<RoleDto> CreateRoleAsync(SaveRoleRequest request, CancellationToken cancellationToken = default)
    {
        var (name, description, permissions) = await ValidateAsync(request, null, cancellationToken);
        var role = new Role { Name = name, NormalizedName = name.ToUpperInvariant(), Description = description,
            MaxDiscountPercent = request.MaxDiscountPercent };
        foreach (var code in permissions) role.Permissions.Add(new RolePermission { Role = role, Permission = code });
        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken);
        Audit(role, new { Permissions = permissions });
        await db.SaveChangesAsync(cancellationToken);
        return await GetRoleAsync(role.Id, cancellationToken);
    }

    public async Task<RoleDto> UpdateRoleAsync(long id, SaveRoleRequest request, CancellationToken cancellationToken = default)
    {
        var role = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            ?? throw new NotFoundException("Role", id);
        if (role.IsSystem) throw new BusinessRuleException("The Administrator role always has every permission and cannot be changed.");
        if (role.Version != request.Version)
            throw new ConflictException("This role was changed by another administrator. Reload and apply your changes again.");
        var (name, description, permissions) = await ValidateAsync(request, id, cancellationToken);

        role.Name = name;
        role.NormalizedName = name.ToUpperInvariant();
        role.Description = description;
        role.MaxDiscountPercent = request.MaxDiscountPercent;
        var old = role.Permissions.Select(p => p.Permission).Order(StringComparer.Ordinal).ToList();
        if (!old.SequenceEqual(permissions))
        {
            foreach (var removed in role.Permissions.Where(p => !permissions.Contains(p.Permission)).ToList())
                role.Permissions.Remove(removed);
            foreach (var added in permissions.Where(code => role.Permissions.All(p => p.Permission != code)))
                role.Permissions.Add(new RolePermission { RoleId = role.Id, Role = role, Permission = added });
            Audit(role, new { Permissions = new { old, @new = permissions } });
            role.Version = request.Version + 1; // the version covers the permissions too
        }
        await db.SaveChangesAsync(cancellationToken);
        access.InvalidateAll(); // every user with this role gets the new permissions on their next request
        return await GetRoleAsync(id, cancellationToken);
    }

    public async Task DeleteRoleAsync(long id, CancellationToken cancellationToken = default)
    {
        var role = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            ?? throw new NotFoundException("Role", id);
        if (role.IsSystem) throw new BusinessRuleException("The Administrator role cannot be deleted.");
        var users = await db.UserRoles.CountAsync(ur => ur.RoleId == id, cancellationToken);
        if (users > 0) throw new BusinessRuleException($"This role is given to {users} user(s). Remove it from them first.");
        db.Roles.Remove(role);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<(string Name, string? Description, List<string> Permissions)> ValidateAsync(SaveRoleRequest request, long? id,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (request.MaxDiscountPercent is < 0 or > 100)
            throw new ValidationException("MaxDiscountPercent", "Enter a maximum discount from 0 to 100 %.");
        if (string.IsNullOrEmpty(name) || name.Length > NameMaxLength) errors["Name"] = [$"Enter the role name (at most {NameMaxLength} characters)."];
        else if (string.Equals(name, SystemRoles.Administrator, StringComparison.OrdinalIgnoreCase)) errors["Name"] = ["This name is reserved."];
        if (description?.Length > DescriptionMaxLength) errors["Description"] = [$"The description must be at most {DescriptionMaxLength} characters."];
        var permissions = (request.Permissions ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var unknown = permissions.Except(Permissions.All).ToList();
        if (unknown.Count > 0) errors["Permissions"] = [$"Unknown permissions: {string.Join(", ", unknown)}."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var normalized = name!.ToUpperInvariant();
        if (await db.Roles.AnyAsync(r => r.NormalizedName == normalized && r.Id != id, cancellationToken))
            throw new ConflictException($"A role named \"{name}\" already exists.");
        return (name, description, permissions);
    }

    /// <summary>The Administrator role is shown with every permission (it always has them all).</summary>
    private static RoleDto Complete(RoleDto role) => role.IsSystem ? role with { Permissions = Permissions.All } : role;

    private void Audit(Role role, object changes) =>
        db.AuditLogs.Add(new AuditLog
        {
            TimestampUtc = clock.GetUtcNow().UtcDateTime,
            UserId = currentUser.UserId,
            UserName = currentUser.UserName,
            Action = AuditAction.Update,
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(CultureInfo.InvariantCulture),
            Changes = JsonSerializer.Serialize(changes),
            ClientMachine = currentUser.ClientMachine,
            ClientIp = currentUser.ClientIp,
        });
}

public interface IAuditQueryService
{
    Task<PagedResult<AuditEntryDto>> SearchAsync(AuditQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetEntityTypesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Search of the audit trail (plan 08 §5).</summary>
internal sealed class AuditQueryService(IApplicationDbContext db, TimeProvider clock) : IAuditQueryService
{
    public async Task<PagedResult<AuditEntryDto>> SearchAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.From is { } f && query.To is { } t && f > t)
            throw new ValidationException("From", "The start date must be on or before the end date.");
        var logs = db.AuditLogs.AsNoTracking().AsQueryable();
        if (query.From is { } from) { var start = DayStartUtc(from); logs = logs.Where(a => a.TimestampUtc >= start); }
        if (query.To is { } to) { var end = DayStartUtc(to.AddDays(1)); logs = logs.Where(a => a.TimestampUtc < end); }
        if (query.UserId is { } userId) logs = logs.Where(a => a.UserId == userId);
        if (query.Action is { } action) logs = logs.Where(a => a.Action == (AuditAction)action);
        if (!string.IsNullOrWhiteSpace(query.EntityType)) logs = logs.Where(a => a.EntityType == query.EntityType);
        if (query.Search?.Trim() is { Length: > 0 } search)
            logs = logs.Where(a => (a.Changes != null && a.Changes.Contains(search)) || (a.EntityId != null && a.EntityId == search)
                || (a.UserName != null && a.UserName.Contains(search)) || (a.ClientMachine != null && a.ClientMachine.Contains(search)));

        var total = await logs.CountAsync(cancellationToken);
        var items = await logs.OrderByDescending(a => a.Id).Skip(query.Skip).Take(query.Take)
            .Select(a => new AuditEntryDto(a.Id, a.TimestampUtc, a.UserId, a.UserName, (AuditActionDto)a.Action, a.EntityType, a.EntityId,
                a.Changes, a.ClientMachine, a.ClientIp))
            .ToListAsync(cancellationToken);
        return new PagedResult<AuditEntryDto>(items, query.Page, query.Take, total);
    }

    public async Task<IReadOnlyList<string>> GetEntityTypesAsync(CancellationToken cancellationToken = default) =>
        await db.AuditLogs.AsNoTracking().Where(a => a.EntityType != null).Select(a => a.EntityType!).Distinct().OrderBy(t => t)
            .ToListAsync(cancellationToken);

    private DateTime DayStartUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, clock.LocalTimeZone);
    }
}
