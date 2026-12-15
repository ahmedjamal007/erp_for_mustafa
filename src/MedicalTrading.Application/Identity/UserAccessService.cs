using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Application.Identity;

/// <summary>What a user is currently allowed to do, as stored in the database right now.</summary>
public sealed record UserAccess(
    long UserId,
    bool IsActive,
    string SecurityStamp,
    IReadOnlyList<string> Roles,
    IReadOnlySet<string> Permissions);

public interface IUserAccessService
{
    Task<UserAccess?> GetAsync(long userId, CancellationToken cancellationToken = default);

    /// <summary>Call after changing a user's roles, status or password so it applies immediately.</summary>
    void Invalidate(long userId);

    /// <summary>Forgets every cached user (e.g. after a database restore replaced the users table).</summary>
    void InvalidateAll();
}

/// <summary>
/// Resolves permissions from the database on each request (with a short cache) instead of
/// freezing them into the token. Deactivating a user or removing a permission therefore takes
/// effect within seconds, without waiting for the token to expire.
/// </summary>
internal sealed class UserAccessService(
    IApplicationDbContext db,
    IMemoryCache cache,
    IOptions<SecurityOptions> options) : IUserAccessService
{
    private const string GenerationKey = "user-access:generation";

    // Every key includes a generation number: InvalidateAll bumps it, so all older entries are ignored and expire.
    private string Key(long userId) => $"user-access:{cache.Get<int>(GenerationKey)}:{userId}";

    public async Task<UserAccess?> GetAsync(long userId, CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(Key(userId), out UserAccess? cached))
            return cached;

        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.SecurityStamp })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
            return null;

        var roles = await db.Roles.AsNoTracking()
            .Where(r => r.UserRoles.Any(ur => ur.UserId == userId))
            .Select(r => new { r.Id, r.Name })
            .ToListAsync(cancellationToken);

        HashSet<string> permissions;
        if (roles.Any(r => r.Name == SystemRoles.Administrator))
        {
            permissions = [.. Permissions.All];
        }
        else
        {
            var roleIds = roles.Select(r => r.Id).ToList();
            permissions = [.. await db.RolePermissions.AsNoTracking()
                .Where(p => roleIds.Contains(p.RoleId))
                .Select(p => p.Permission)
                .Distinct()
                .ToListAsync(cancellationToken)];
        }

        var access = new UserAccess(userId, user.IsActive, user.SecurityStamp,
            roles.Select(r => r.Name).ToList(), permissions);
        cache.Set(Key(userId), access, TimeSpan.FromSeconds(options.Value.AccessCacheSeconds));
        return access;
    }

    public void Invalidate(long userId) => cache.Remove(Key(userId));

    public void InvalidateAll() => cache.Set(GenerationKey, cache.Get<int>(GenerationKey) + 1);
}
