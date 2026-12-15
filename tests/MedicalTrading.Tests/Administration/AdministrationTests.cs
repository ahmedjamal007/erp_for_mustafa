using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Administration;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Administration;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Infrastructure.Identity;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Inventory;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Administration;

public sealed class AdministrationTests : IDisposable
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly FakeClock _clock = new(new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc));
    private readonly PasswordHasher _hasher = new();
    private readonly CountingAccess _access = new();
    private AppDbContext _db = null!;
    private long _adminRoleId;
    private long _clerkRoleId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    /// <summary>Users: 1 = admin (the only administrator), 2 = clerk. Acting user = <paramref name="actingUserId"/>.</summary>
    private async Task<(UserAdminService Users, RoleAdminService Roles)> SetupAsync(long actingUserId = 1)
    {
        _db?.Dispose();
        _db = TestDb.Create(new TestUser(actingUserId, $"user{actingUserId}"), _clock, _dbName);
        if (!await _db.Roles.AnyAsync(Ct))
        {
            var admin = new Role { Name = SystemRoles.Administrator, NormalizedName = "ADMINISTRATOR", IsSystem = true };
            var clerk = new Role { Name = "Clerk", NormalizedName = "CLERK" };
            clerk.Permissions.Add(new RolePermission { Role = clerk, Permission = Permissions.Inventory.View });
            var u1 = new User { UserName = "admin", NormalizedUserName = "ADMIN", FullName = "Admin", PasswordHash = _hasher.Hash("Admin123") };
            u1.UserRoles.Add(new UserRole { User = u1, Role = admin });
            var u2 = new User { UserName = "clerk", NormalizedUserName = "CLERK", FullName = "Clerk", PasswordHash = _hasher.Hash("Clerk123") };
            u2.UserRoles.Add(new UserRole { User = u2, Role = clerk });
            _db.AddRange(u1, u2);
            await _db.SaveChangesAsync(Ct);
        }
        _adminRoleId = (await _db.Roles.SingleAsync(r => r.IsSystem, Ct)).Id;
        _clerkRoleId = (await _db.Roles.SingleAsync(r => r.Name == "Clerk", Ct)).Id;
        var user = new TestUser(actingUserId, $"user{actingUserId}");
        return (new UserAdminService(_db, _hasher, _access, user, _clock, Options.Create(new SecurityOptions())),
            new RoleAdminService(_db, _access, user, _clock));
    }

    private static CreateUserRequest NewUser(string userName, params long[] roles) =>
        new(userName, "New Person", "0912 345 678", null, roles, "Secret123", false);

    [Fact]
    public async Task Creating_a_user_checks_the_name_the_password_and_the_roles()
    {
        var (users, _) = await SetupAsync();

        var created = await users.CreateUserAsync(NewUser("sara.m", _clerkRoleId), Ct);
        Assert.Equal("sara.m", created.UserName);
        Assert.Equal([_clerkRoleId], created.RoleIds);

        await Assert.ThrowsAsync<ConflictException>(() => users.CreateUserAsync(NewUser("SARA.M", _clerkRoleId), Ct)); // case-insensitive
        await Assert.ThrowsAsync<ValidationException>(() => users.CreateUserAsync(NewUser("has space", _clerkRoleId), Ct));
        await Assert.ThrowsAsync<ValidationException>(() => users.CreateUserAsync(NewUser("norole"), Ct));
        var weak = await Assert.ThrowsAsync<ValidationException>(() => users.CreateUserAsync(NewUser("weak", _clerkRoleId) with { Password = "short" }, Ct));
        Assert.Contains("Password", weak.Errors.Keys);
    }

    [Fact]
    public async Task Nobody_can_deactivate_themselves_or_drop_their_own_administrator_role()
    {
        var (users, _) = await SetupAsync(actingUserId: 1);
        var me = await users.GetUserAsync(1, Ct);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            users.UpdateUserAsync(1, new UpdateUserRequest("Admin", null, null, me.RoleIds, false, me.Version), Ct));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            users.UpdateUserAsync(1, new UpdateUserRequest("Admin", null, null, [_clerkRoleId], true, me.Version), Ct));
    }

    [Fact]
    public async Task The_last_active_administrator_is_always_kept()
    {
        var (users, _) = await SetupAsync(actingUserId: 2); // the clerk managing users
        var admin = await users.GetUserAsync(1, Ct);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            users.UpdateUserAsync(1, new UpdateUserRequest("Admin", null, null, admin.RoleIds, false, admin.Version), Ct));

        // With a second administrator it is allowed, and the deactivated one's sessions end.
        await users.CreateUserAsync(NewUser("admin2", _adminRoleId), Ct);
        var stampBefore = (await _db.Users.AsNoTracking().SingleAsync(u => u.Id == 1, Ct)).SecurityStamp;
        var updated = await users.UpdateUserAsync(1, new UpdateUserRequest("Admin", null, null, admin.RoleIds, false, admin.Version), Ct);
        Assert.False(updated.IsActive);
        Assert.NotEqual(stampBefore, (await _db.Users.AsNoTracking().SingleAsync(u => u.Id == 1, Ct)).SecurityStamp);
        Assert.Contains(1L, _access.Invalidated);
    }

    [Fact]
    public async Task Role_changes_are_recorded_and_bump_the_version()
    {
        var (users, _) = await SetupAsync();
        var clerk = await users.GetUserAsync(2, Ct);

        var updated = await users.UpdateUserAsync(2, new UpdateUserRequest("Clerk", null, null, [_clerkRoleId, _adminRoleId], true, clerk.Version), Ct);

        Assert.Equal(clerk.Version + 1, updated.Version);
        Assert.Contains(await _db.AuditLogs.ToListAsync(Ct), a => a.EntityType == nameof(User) && a.Changes!.Contains("Roles", StringComparison.Ordinal));
        await Assert.ThrowsAsync<ConflictException>(() => // the old version is now stale
            users.UpdateUserAsync(2, new UpdateUserRequest("Clerk", null, null, [_clerkRoleId], true, clerk.Version), Ct));
    }

    [Fact]
    public async Task Setting_a_password_ends_sessions_unlocks_and_is_audited_without_the_password()
    {
        var (users, _) = await SetupAsync();
        var clerk = await _db.Users.SingleAsync(u => u.Id == 2, Ct);
        clerk.LockoutEndUtc = _clock.UtcNow.AddMinutes(10);
        clerk.AccessFailedCount = 3;
        await _db.SaveChangesAsync(Ct);
        var stamp = clerk.SecurityStamp;

        await Assert.ThrowsAsync<ValidationException>(() => users.SetPasswordAsync(2, new SetPasswordRequest("abc", false), Ct));
        await users.SetPasswordAsync(2, new SetPasswordRequest("NewPass123", MustChangePassword: true), Ct);

        var after = await _db.Users.AsNoTracking().SingleAsync(u => u.Id == 2, Ct);
        Assert.Equal(PasswordCheck.Success, _hasher.Verify(after.PasswordHash, "NewPass123"));
        Assert.NotEqual(stamp, after.SecurityStamp);
        Assert.Null(after.LockoutEndUtc);
        Assert.True(after.MustChangePassword);
        var audit = await _db.AuditLogs.SingleAsync(a => a.Action == AuditAction.PasswordChanged, Ct);
        Assert.DoesNotContain("NewPass123", audit.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Roles_permissions_are_checked_and_applied_at_once()
    {
        var (_, roles) = await SetupAsync();

        var created = await roles.CreateRoleAsync(new SaveRoleRequest("Driver", null, [Permissions.Rates.View], 0), Ct);
        await Assert.ThrowsAsync<ValidationException>(() => roles.CreateRoleAsync(new SaveRoleRequest("Bad", null, ["no.such"], 0), Ct));
        await Assert.ThrowsAsync<ValidationException>(() => roles.CreateRoleAsync(new SaveRoleRequest("administrator", null, [], 0), Ct));
        await Assert.ThrowsAsync<ConflictException>(() => roles.CreateRoleAsync(new SaveRoleRequest("driver", null, [], 0), Ct));

        var updated = await roles.UpdateRoleAsync(created.Id,
            new SaveRoleRequest("Driver", "deliveries", [Permissions.Rates.View, Permissions.Inventory.View], created.Version), Ct);
        Assert.Equal([Permissions.Inventory.View, Permissions.Rates.View], updated.Permissions);
        Assert.Equal(created.Version + 1, updated.Version);
        Assert.True(_access.InvalidatedAll > 0);
    }

    [Fact]
    public async Task The_administrator_role_is_fixed_and_a_role_in_use_cannot_be_deleted()
    {
        var (_, roles) = await SetupAsync();

        var admin = (await roles.GetRolesAsync(Ct)).Single(r => r.IsSystem);
        Assert.Equal(Permissions.All.Count, admin.Permissions.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => roles.UpdateRoleAsync(_adminRoleId, new SaveRoleRequest("X", null, [], admin.Version), Ct));
        await Assert.ThrowsAsync<BusinessRuleException>(() => roles.DeleteRoleAsync(_adminRoleId, Ct));
        await Assert.ThrowsAsync<BusinessRuleException>(() => roles.DeleteRoleAsync(_clerkRoleId, Ct)); // given to the clerk

        var unused = await roles.CreateRoleAsync(new SaveRoleRequest("Temp", null, [], 0), Ct);
        await roles.DeleteRoleAsync(unused.Id, Ct);
        Assert.DoesNotContain(await roles.GetRolesAsync(Ct), r => r.Name == "Temp");
    }

    [Fact]
    public async Task Audit_search_filters_by_user_action_type_date_and_text()
    {
        var (users, _) = await SetupAsync();
        await users.SetPasswordAsync(2, new SetPasswordRequest("NewPass123", false), Ct);
        var audit = new AuditQueryService(_db, _clock);

        var passwords = await audit.SearchAsync(new AuditQuery { Action = AuditActionDto.PasswordChanged }, Ct);
        Assert.Equal("2", Assert.Single(passwords.Items).EntityId);
        Assert.Equal(1, (await audit.SearchAsync(new AuditQuery { Search = "administrator", UserId = 1 }, Ct)).TotalCount);
        Assert.Equal(0, (await audit.SearchAsync(new AuditQuery { From = new DateOnly(2027, 1, 1) }, Ct)).TotalCount);
        Assert.Contains(nameof(User), await audit.GetEntityTypesAsync(Ct));
    }

    private sealed class CountingAccess : IUserAccessService
    {
        public List<long> Invalidated { get; } = [];
        public int InvalidatedAll { get; private set; }
        public Task<UserAccess?> GetAsync(long userId, CancellationToken cancellationToken = default) => Task.FromResult<UserAccess?>(null);
        public void Invalidate(long userId) => Invalidated.Add(userId);
        public void InvalidateAll() => InvalidatedAll++;
    }
}
