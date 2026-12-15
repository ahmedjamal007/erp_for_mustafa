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
using Microsoft.Extensions.Options;

namespace MedicalTrading.Application.Administration;

public interface IUserAdminService
{
    Task<PagedResult<UserListItemDto>> GetUsersAsync(UserQuery query, CancellationToken cancellationToken = default);
    Task<UserDto> GetUserAsync(long id, CancellationToken cancellationToken = default);
    Task<UserDto> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> UpdateUserAsync(long id, UpdateUserRequest request, CancellationToken cancellationToken = default);
    Task SetPasswordAsync(long id, SetPasswordRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> UnlockAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>
/// User accounts (plan 08 §4). Accounts are never deleted, only deactivated (U3). Nobody can lock themselves out of
/// administration, and the last active administrator is always kept.
/// </summary>
internal sealed class UserAdminService(
    IApplicationDbContext db,
    IPasswordHasher hasher,
    IUserAccessService access,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<SecurityOptions> security) : IUserAdminService
{
    public async Task<PagedResult<UserListItemDto>> GetUsersAsync(UserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var users = db.Users.AsNoTracking().AsQueryable();
        if (!query.IncludeInactive) users = users.Where(u => u.IsActive);
        if (Clean(query.Search) is { } search)
            users = users.Where(u => u.UserName.Contains(search) || u.FullName.Contains(search) || (u.Phone != null && u.Phone.Contains(search)));
        var total = await users.CountAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await users.OrderBy(u => u.FullName).Skip(query.Skip).Take(query.Take)
            .Select(u => new
            {
                u.Id, u.UserName, u.FullName, u.Phone, u.IsActive, u.LockoutEndUtc, u.LastLoginAtUtc,
                Roles = u.UserRoles.Select(r => r.Role.Name).ToList(),
            })
            .ToListAsync(cancellationToken);
        return new PagedResult<UserListItemDto>(
            [.. rows.Select(u => new UserListItemDto(u.Id, u.UserName, u.FullName, u.Phone, [.. u.Roles.Order(StringComparer.Ordinal)],
                u.IsActive, u.LockoutEndUtc > now, u.LastLoginAtUtc))],
            query.Page, query.Take, total);
    }

    public async Task<UserDto> GetUserAsync(long id, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.UserRoles).FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
            ?? throw new NotFoundException("User", id);
        return ToDto(user);
    }

    public async Task<UserDto> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, List<string>>();
        var userName = Clean(request.UserName);
        if (userName is null || userName.Length is < User.UserNameMinLength or > User.UserNameMaxLength
            || !userName.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
            Add(errors, "UserName", $"The user name must be {User.UserNameMinLength}–{User.UserNameMaxLength} letters or digits (. _ - allowed), without spaces.");
        ValidateDetails(request.FullName, request.Phone, request.Notes, errors);
        foreach (var e in PasswordPolicy.Validate(request.Password, security.Value.MinPasswordLength)) Add(errors, "Password", e);
        Throw(errors);

        var normalized = PasswordPolicy.NormalizeUserName(userName!);
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.NormalizedUserName == normalized, cancellationToken))
            throw new ConflictException($"The user name \"{userName}\" is already used.");
        var roles = await LoadRolesAsync(request.RoleIds, cancellationToken);

        var user = new User
        {
            UserName = userName!,
            NormalizedUserName = normalized,
            FullName = Clean(request.FullName)!,
            Phone = Clean(request.Phone),
            Notes = Clean(request.Notes),
            PasswordHash = hasher.Hash(request.Password),
            MustChangePassword = request.MustChangePassword,
        };
        foreach (var role in roles) user.UserRoles.Add(new UserRole { User = user, Role = role });
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return await GetUserAsync(user.Id, cancellationToken);
    }

    public async Task<UserDto> UpdateUserAsync(long id, UpdateUserRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, List<string>>();
        ValidateDetails(request.FullName, request.Phone, request.Notes, errors);
        Throw(errors);

        var user = await db.Users.Include(u => u.UserRoles).ThenInclude(r => r.Role).FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
            ?? throw new NotFoundException("User", id);
        if (user.Version != request.Version)
            throw new ConflictException("This user was changed by another administrator. Reload and apply your changes again.");
        var roles = await LoadRolesAsync(request.RoleIds, cancellationToken);

        var wasAdmin = user.UserRoles.Any(r => r.Role.Name == SystemRoles.Administrator);
        var staysAdmin = roles.Any(r => r.Name == SystemRoles.Administrator);
        if (id == currentUser.UserId)
        {
            if (!request.IsActive) throw new BusinessRuleException("You cannot deactivate your own account.");
            if (wasAdmin && !staysAdmin) throw new BusinessRuleException("You cannot remove the Administrator role from your own account.");
        }
        if (wasAdmin && user.IsActive && (!staysAdmin || !request.IsActive) && !await OtherActiveAdministratorExistsAsync(id, cancellationToken))
            throw new BusinessRuleException("This is the last active administrator: it must stay active and keep the Administrator role.");

        user.FullName = Clean(request.FullName)!;
        user.Phone = Clean(request.Phone);
        user.Notes = Clean(request.Notes);
        var deactivated = user.IsActive && !request.IsActive;
        user.IsActive = request.IsActive;

        // Roles: replace the set; the change is recorded explicitly (join rows are not audited by themselves).
        var oldRoles = user.UserRoles.Select(r => r.Role.Name).Order(StringComparer.Ordinal).ToList();
        var newRoles = roles.Select(r => r.Name).Order(StringComparer.Ordinal).ToList();
        if (!oldRoles.SequenceEqual(newRoles))
        {
            foreach (var removed in user.UserRoles.Where(ur => roles.All(r => r.Id != ur.RoleId)).ToList())
                user.UserRoles.Remove(removed);
            foreach (var added in roles.Where(r => user.UserRoles.All(ur => ur.RoleId != r.Id)))
                user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = added.Id });
            Audit(AuditAction.Update, user, new { Roles = new { old = oldRoles, @new = newRoles } });
            user.Version = request.Version + 1; // the user's version covers their roles too
        }
        if (deactivated) user.RotateSecurityStamp(); // their open sessions end at once

        await db.SaveChangesAsync(cancellationToken);
        access.Invalidate(user.Id);
        return await GetUserAsync(id, cancellationToken);
    }

    public async Task SetPasswordAsync(long id, SetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = PasswordPolicy.Validate(request.NewPassword, security.Value.MinPasswordLength);
        if (errors.Count > 0)
            throw new ValidationException(new Dictionary<string, string[]> { ["NewPassword"] = [.. errors] });
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken) ?? throw new NotFoundException("User", id);

        user.PasswordHash = hasher.Hash(request.NewPassword);
        user.MustChangePassword = request.MustChangePassword;
        user.AccessFailedCount = 0;
        user.LockoutEndUtc = null;
        user.RotateSecurityStamp(); // sessions opened with the old password end
        Audit(AuditAction.PasswordChanged, user, new { reason = "Set by an administrator", mustChange = request.MustChangePassword });
        await db.SaveChangesAsync(cancellationToken);
        access.Invalidate(user.Id);
    }

    public async Task<UserDto> UnlockAsync(long id, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken) ?? throw new NotFoundException("User", id);
        if (user.LockoutEndUtc is not null || user.AccessFailedCount > 0)
        {
            user.LockoutEndUtc = null;
            user.AccessFailedCount = 0;
            Audit(AuditAction.SensitiveOperation, user, new { action = "Unlocked by an administrator" });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetUserAsync(id, cancellationToken);
    }

    // ------------------------------------------------------------ helpers

    private async Task<bool> OtherActiveAdministratorExistsAsync(long exceptUserId, CancellationToken cancellationToken) =>
        await db.Users.AnyAsync(u => u.Id != exceptUserId && u.IsActive && u.UserRoles.Any(r => r.Role.Name == SystemRoles.Administrator),
            cancellationToken);

    private async Task<List<Role>> LoadRolesAsync(IReadOnlyList<long>? roleIds, CancellationToken cancellationToken)
    {
        var ids = (roleIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationException("RoleIds", "Choose at least one role.");
        var roles = await db.Roles.Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        if (roles.Count != ids.Count) throw new ValidationException("RoleIds", "A chosen role no longer exists. Reload and try again.");
        return roles;
    }

    private static void ValidateDetails(string? fullName, string? phone, string? notes, Dictionary<string, List<string>> errors)
    {
        var name = Clean(fullName);
        if (name is null || name.Length > User.FullNameMaxLength) Add(errors, "FullName", $"Enter the full name (at most {User.FullNameMaxLength} characters).");
        if (Clean(phone) is { } p && (p.Length > User.PhoneMaxLength || !p.Any(char.IsDigit) || !p.All(c => char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')')))
            Add(errors, "Phone", "Enter a valid phone number (digits, spaces, +, - and brackets).");
        if (Clean(notes)?.Length > User.NotesMaxLength) Add(errors, "Notes", $"Notes must be at most {User.NotesMaxLength} characters.");
    }

    private void Audit(AuditAction action, User user, object details) =>
        db.AuditLogs.Add(new AuditLog
        {
            TimestampUtc = clock.GetUtcNow().UtcDateTime,
            UserId = currentUser.UserId,
            UserName = currentUser.UserName,
            Action = action,
            EntityType = nameof(User),
            EntityId = user.Id.ToString(CultureInfo.InvariantCulture),
            Changes = JsonSerializer.Serialize(details),
            ClientMachine = currentUser.ClientMachine,
            ClientIp = currentUser.ClientIp,
        });

    private UserDto ToDto(User u) => new(u.Id, u.UserName, u.FullName, u.Phone, u.Notes, [.. u.UserRoles.Select(r => r.RoleId)], u.IsActive,
        u.IsLockedOut(clock.GetUtcNow().UtcDateTime), u.MustChangePassword, u.LastLoginAtUtc, u.CreatedAtUtc, u.Version);

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static void Add(Dictionary<string, List<string>> errors, string field, string message)
    {
        if (!errors.TryGetValue(field, out var list)) errors[field] = list = [];
        list.Add(message);
    }

    private static void Throw(Dictionary<string, List<string>> errors)
    {
        if (errors.Count > 0) throw new ValidationException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }
}
