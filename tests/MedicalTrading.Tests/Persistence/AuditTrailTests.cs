using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Infrastructure.Persistence.Conventions;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Persistence;

public sealed class AuditTrailTests
{
    private static User NewUser() => new()
    {
        UserName = "ahmed",
        NormalizedUserName = "AHMED",
        FullName = "Ahmed Ali",
        PasswordHash = "SECRET-HASH",
    };

    [Fact]
    public async Task Insert_stamps_creator_and_writes_audit_without_secrets()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = TestDb.Create(new TestUser(7, "admin"));
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        Assert.Equal(7, user.CreatedByUserId);
        Assert.Equal(1, user.Version);
        var log = await db.AuditLogs.SingleAsync(ct);
        Assert.Equal(AuditAction.Create, log.Action);
        Assert.Equal(user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), log.EntityId);
        Assert.Equal("TEST-PC", log.ClientMachine);
        Assert.Contains("Ahmed Ali", log.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-HASH", log.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_increments_version_and_records_old_and_new_values()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        user.FullName = "Ahmed Ali Hassan";
        await db.SaveChangesAsync(ct);

        Assert.Equal(2, user.Version);
        var update = await db.AuditLogs.SingleAsync(a => a.Action == AuditAction.Update, ct);
        Assert.Contains("Ahmed Ali Hassan", update.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bookkeeping_only_changes_are_not_audited_and_do_not_bump_version()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        user.LastLoginAtUtc = DateTime.UtcNow; // [NotAudited]
        await db.SaveChangesAsync(ct);

        Assert.Equal(1, user.Version);
        Assert.Equal(1, await db.AuditLogs.CountAsync(ct));
    }

    [Fact]
    public async Task Deleting_a_soft_deletable_record_keeps_the_row_and_hides_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var name = Guid.NewGuid().ToString();
        await using (var db = TestDb.Create(name: name))
        {
            db.Users.Add(NewUser());
            await db.SaveChangesAsync(ct);
            db.Users.Remove(await db.Users.SingleAsync(ct));
            await db.SaveChangesAsync(ct);
        }

        await using var check = TestDb.Create(name: name);
        Assert.Empty(await check.Users.ToListAsync(ct));
        var row = await check.Users.IgnoreQueryFilters().SingleAsync(ct);
        Assert.True(row.IsDeleted);
        Assert.Contains(await check.AuditLogs.ToListAsync(ct), a => a.Action == AuditAction.SoftDelete);
    }

    [Theory]
    [InlineData("Users", "users")]
    [InlineData("RolePermissions", "role_permissions")]
    [InlineData("CreatedAtUtc", "created_at_utc")]
    [InlineData("PK_UserRoles", "pk_user_roles")]
    [InlineData("IX_Users_NormalizedUserName", "ix_users_normalized_user_name")]
    [InlineData("FK_UserRoles_Roles_RoleId", "fk_user_roles_roles_role_id")]
    [InlineData("SKU", "sku")]
    public void Snake_case_naming(string input, string expected) =>
        Assert.Equal(expected, SnakeCaseNaming.ToSnakeCase(input));
}
