using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Auth;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Application.Identity;

public interface IAuthService
{
    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<CurrentUserDto> GetCurrentUserAsync(long userId, CancellationToken cancellationToken = default);
    /// <summary>Changes the password and returns a fresh token (old tokens stop working).</summary>
    Task<LoginResponse> ChangePasswordAsync(long userId, ChangePasswordRequest request, CancellationToken cancellationToken = default);
}

internal sealed class AuthService(
    IApplicationDbContext db,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    IUserAccessService userAccess,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<SecurityOptions> options,
    ILogger<AuthService> logger) : IAuthService
{
    // Verified when the user does not exist, so response time does not reveal valid user names.
    private static string? s_dummyHash;

    private readonly SecurityOptions _options = options.Value;

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
            throw new AuthenticationFailedException();

        var now = clock.GetUtcNow().UtcDateTime;
        var normalized = PasswordPolicy.NormalizeUserName(request.UserName);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == normalized, cancellationToken);

        if (user is null)
        {
            s_dummyHash ??= passwordHasher.Hash(Guid.NewGuid().ToString());
            passwordHasher.Verify(s_dummyHash, request.Password);
            await RecordAsync(AuditAction.LoginFailed, null, request.UserName, "Unknown user name", cancellationToken);
            throw new AuthenticationFailedException();
        }

        if (user.IsLockedOut(now))
        {
            await RecordAsync(AuditAction.LoginFailed, user, user.UserName, "Account locked", cancellationToken);
            throw new AuthenticationFailedException(
                $"This account is temporarily locked after too many failed attempts. Try again after {_options.LockoutMinutes} minutes or ask an administrator.");
        }

        var check = passwordHasher.Verify(user.PasswordHash, request.Password);
        if (check == PasswordCheck.Failed)
        {
            user.AccessFailedCount++;
            var reason = "Wrong password";
            if (user.AccessFailedCount >= _options.MaxFailedAccessAttempts)
            {
                user.LockoutEndUtc = now.AddMinutes(_options.LockoutMinutes);
                user.AccessFailedCount = 0;
                reason = "Wrong password; account locked";
                logger.LogWarning("User {UserName} locked out after repeated failed sign-ins", user.UserName);
            }
            await RecordAsync(AuditAction.LoginFailed, user, user.UserName, reason, cancellationToken);
            throw new AuthenticationFailedException();
        }

        if (!user.IsActive)
        {
            await RecordAsync(AuditAction.LoginFailed, user, user.UserName, "Account deactivated", cancellationToken);
            throw new AuthenticationFailedException("This account has been deactivated. Contact an administrator.");
        }

        if (check == PasswordCheck.SuccessRehashNeeded)
            user.PasswordHash = passwordHasher.Hash(request.Password);

        user.AccessFailedCount = 0;
        user.LockoutEndUtc = null;
        user.LastLoginAtUtc = now;
        await RecordAsync(AuditAction.LoginSucceeded, user, user.UserName, null, cancellationToken);

        return await IssueTokenAsync(user, cancellationToken);
    }

    public async Task<CurrentUserDto> GetCurrentUserAsync(long userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);
        return await ToDtoAsync(user, cancellationToken);
    }

    public async Task<LoginResponse> ChangePasswordAsync(long userId, ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);

        if (passwordHasher.Verify(user.PasswordHash, request.CurrentPassword) == PasswordCheck.Failed)
            throw new ValidationException(nameof(request.CurrentPassword), "The current password is incorrect.");

        var errors = PasswordPolicy.Validate(request.NewPassword, _options.MinPasswordLength).ToList();
        if (request.NewPassword == request.CurrentPassword)
            errors.Add("The new password must be different from the current password.");
        if (errors.Count > 0)
            throw new ValidationException(new Dictionary<string, string[]> { [nameof(request.NewPassword)] = [.. errors] });

        user.PasswordHash = passwordHasher.Hash(request.NewPassword);
        user.MustChangePassword = false;
        user.RotateSecurityStamp();
        await RecordAsync(AuditAction.PasswordChanged, user, user.UserName, null, cancellationToken);
        userAccess.Invalidate(user.Id);

        return await IssueTokenAsync(user, cancellationToken);
    }

    private async Task<LoginResponse> IssueTokenAsync(User user, CancellationToken cancellationToken)
    {
        var (token, expires) = tokenService.CreateAccessToken(user);
        return new LoginResponse(token, expires, await ToDtoAsync(user, cancellationToken));
    }

    private async Task<CurrentUserDto> ToDtoAsync(User user, CancellationToken cancellationToken)
    {
        var access = await userAccess.GetAsync(user.Id, cancellationToken)
            ?? throw new NotFoundException("User", user.Id);
        return new CurrentUserDto(user.Id, user.UserName, user.FullName, user.MustChangePassword,
            access.Roles, [.. access.Permissions.Order(StringComparer.Ordinal)]);
    }

    /// <summary>Adds a security event to the audit trail and saves pending changes with it.</summary>
    private async Task RecordAsync(AuditAction action, User? user, string userName, string? reason, CancellationToken cancellationToken)
    {
        db.AuditLogs.Add(new AuditLog
        {
            TimestampUtc = clock.GetUtcNow().UtcDateTime,
            UserId = user?.Id,
            UserName = userName.Length > 100 ? userName[..100] : userName,
            Action = action,
            EntityType = nameof(User),
            EntityId = user?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Changes = reason is null ? null : JsonSerializer.Serialize(new { reason }),
            ClientMachine = currentUser.ClientMachine,
            ClientIp = currentUser.ClientIp,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
