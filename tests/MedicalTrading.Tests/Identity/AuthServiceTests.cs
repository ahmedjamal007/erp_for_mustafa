using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Auth;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Infrastructure.Identity;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Identity;

public sealed class AuthServiceTests : IDisposable
{
    private readonly FakeClock _clock = new(new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc));
    private readonly AppDbContext _db;
    private readonly PasswordHasher _hasher = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly SecurityOptions _options = new() { MaxFailedAccessAttempts = 3, LockoutMinutes = 15 };

    public AuthServiceTests() => _db = TestDb.Create(clock: _clock);

    public void Dispose()
    {
        _db.Dispose();
        _cache.Dispose();
    }

    private AuthService CreateService() => new(
        _db, _hasher, new FakeTokenService(), CreateAccess(), new TestUser(null, null), _clock,
        Options.Create(_options), NullLogger<AuthService>.Instance);

    private UserAccessService CreateAccess() => new(_db, _cache, Options.Create(_options));

    private async Task<User> SeedUserAsync(string password = "Secret123", bool active = true, string role = SystemRoles.Administrator)
    {
        var r = new Role { Name = role, NormalizedName = role.ToUpperInvariant() };
        var user = new User
        {
            UserName = "Cashier1",
            NormalizedUserName = "CASHIER1",
            FullName = "Cashier One",
            PasswordHash = _hasher.Hash(password),
            IsActive = active,
        };
        user.UserRoles.Add(new UserRole { User = user, Role = r });
        _db.Users.Add(user);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return user;
    }

    [Fact]
    public async Task Login_with_correct_password_returns_token_and_all_admin_permissions()
    {
        await SeedUserAsync();

        var result = await CreateService().LoginAsync(new LoginRequest("cashier1", "Secret123"), TestContext.Current.CancellationToken);

        Assert.Equal("token-for-Cashier1", result.AccessToken);
        Assert.Equal(Permissions.All.Order(), result.User.Permissions.Order());
        Assert.Contains(await _db.AuditLogs.ToListAsync(TestContext.Current.CancellationToken), a => a.Action == AuditAction.LoginSucceeded);
    }

    [Fact]
    public async Task Login_with_unknown_user_fails_with_generic_message()
    {
        var ex = await Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            CreateService().LoginAsync(new LoginRequest("nobody", "whatever1"), TestContext.Current.CancellationToken));
        Assert.Equal("Invalid user name or password.", ex.Message);
    }

    [Fact]
    public async Task Repeated_wrong_passwords_lock_the_account_until_lockout_expires()
    {
        await SeedUserAsync();
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < _options.MaxFailedAccessAttempts; i++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => service.LoginAsync(new LoginRequest("cashier1", "wrong"), ct));

        // Even the correct password is refused while locked.
        var locked = await Assert.ThrowsAsync<AuthenticationFailedException>(() => service.LoginAsync(new LoginRequest("cashier1", "Secret123"), ct));
        Assert.Contains("locked", locked.Message, StringComparison.OrdinalIgnoreCase);

        _clock.UtcNow = _clock.UtcNow.AddMinutes(_options.LockoutMinutes + 1);
        var ok = await service.LoginAsync(new LoginRequest("cashier1", "Secret123"), ct);
        Assert.NotNull(ok.AccessToken);
    }

    [Fact]
    public async Task Deactivated_user_cannot_sign_in()
    {
        await SeedUserAsync(active: false);
        var ex = await Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            CreateService().LoginAsync(new LoginRequest("cashier1", "Secret123"), TestContext.Current.CancellationToken));
        Assert.Contains("deactivated", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Changing_password_rotates_security_stamp_and_clears_must_change_flag()
    {
        var user = await SeedUserAsync();
        user.MustChangePassword = true;
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var oldStamp = user.SecurityStamp;

        await CreateService().ChangePasswordAsync(user.Id, new ChangePasswordRequest("Secret123", "NewSecret456"), TestContext.Current.CancellationToken);

        Assert.NotEqual(oldStamp, user.SecurityStamp);
        Assert.False(user.MustChangePassword);
        Assert.Equal(PasswordCheck.Success, _hasher.Verify(user.PasswordHash, "NewSecret456"));
    }

    [Fact]
    public async Task Weak_new_password_is_rejected()
    {
        var user = await SeedUserAsync();
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            CreateService().ChangePasswordAsync(user.Id, new ChangePasswordRequest("Secret123", "short"), TestContext.Current.CancellationToken));
        Assert.True(ex.Errors.ContainsKey("NewPassword"));
    }

    [Fact]
    public async Task Non_admin_role_gets_only_its_granted_permissions()
    {
        var user = await SeedUserAsync(role: "Cashier");
        var role = await _db.Roles.SingleAsync(TestContext.Current.CancellationToken);
        _db.RolePermissions.Add(new RolePermission { RoleId = role.Id, Permission = Permissions.Users.View });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var access = await CreateAccess().GetAsync(user.Id, TestContext.Current.CancellationToken);

        Assert.Equal([Permissions.Users.View], access!.Permissions);
    }

    private sealed class FakeTokenService : ITokenService
    {
        public (string Token, DateTime ExpiresAtUtc) CreateAccessToken(User user) => ($"token-for-{user.UserName}", DateTime.UtcNow.AddHours(1));
    }
}
