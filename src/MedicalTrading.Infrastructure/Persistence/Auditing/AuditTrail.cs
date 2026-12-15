using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace MedicalTrading.Infrastructure.Persistence.Auditing;

/// <summary>
/// Stamps <see cref="AuditableEntity"/> fields, enforces soft delete, bumps the concurrency
/// version, and produces one <see cref="AuditLog"/> row per changed entity.
/// </summary>
internal static class AuditTrail
{
    private static readonly HashSet<string> BookkeepingProperties =
    [
        nameof(AuditableEntity.CreatedAtUtc), nameof(AuditableEntity.CreatedByUserId),
        nameof(AuditableEntity.UpdatedAtUtc), nameof(AuditableEntity.UpdatedByUserId),
        nameof(AuditableEntity.Version),
        nameof(ISoftDeletable.IsDeleted), nameof(ISoftDeletable.DeletedAtUtc), nameof(ISoftDeletable.DeletedByUserId),
    ];

    private static readonly ConcurrentDictionary<PropertyInfo, bool> NotAuditedCache = new();

    internal sealed record Pending(AuditableEntity Entity, AuditLog Log);

    public static List<Pending> Prepare(ChangeTracker changeTracker, ICurrentUser user, DateTime now)
    {
        var pending = new List<Pending>();

        foreach (var entry in changeTracker.Entries<AuditableEntity>().ToList())
        {
            AuditAction action;
            Dictionary<string, object?> changes;

            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAtUtc = now;
                    entry.Entity.CreatedByUserId = user.UserId;
                    entry.Entity.Version = 1;
                    action = AuditAction.Create;
                    changes = AuditedProperties(entry).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue);
                    break;

                case EntityState.Deleted when entry.Entity is ISoftDeletable softDeletable:
                    // Business records are never physically removed: convert to a soft delete.
                    entry.State = EntityState.Modified;
                    softDeletable.IsDeleted = true;
                    softDeletable.DeletedAtUtc = now;
                    softDeletable.DeletedByUserId = user.UserId;
                    BumpVersion(entry, now, user);
                    action = AuditAction.SoftDelete;
                    changes = [];
                    break;

                case EntityState.Deleted:
                    action = AuditAction.Delete;
                    changes = AuditedProperties(entry).ToDictionary(p => p.Metadata.Name, p => p.OriginalValue);
                    break;

                case EntityState.Modified:
                    var modified = AuditedProperties(entry)
                        .Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue))
                        .ToList();
                    var softDeleted = entry.Entity is ISoftDeletable { IsDeleted: true }
                        && entry.Property(nameof(ISoftDeletable.IsDeleted)).IsModified;
                    if (modified.Count == 0 && !softDeleted)
                        continue; // only bookkeeping fields changed (e.g. last-login time): not a business change
                    BumpVersion(entry, now, user);
                    action = softDeleted ? AuditAction.SoftDelete : AuditAction.Update;
                    changes = modified.ToDictionary(
                        p => p.Metadata.Name,
                        p => (object?)new { old = p.OriginalValue, @new = p.CurrentValue });
                    break;

                default:
                    continue;
            }

            pending.Add(new Pending(entry.Entity, new AuditLog
            {
                TimestampUtc = now,
                UserId = user.UserId,
                UserName = user.UserName,
                Action = action,
                EntityType = entry.Metadata.ClrType.Name,
                Changes = changes.Count == 0 ? null : JsonSerializer.Serialize(changes),
                ClientMachine = user.ClientMachine,
                ClientIp = user.ClientIp,
            }));
        }

        return pending;
    }

    /// <summary>After the save: database-generated ids are now known.</summary>
    public static IEnumerable<AuditLog> Complete(List<Pending> pending) =>
        pending.Select(p =>
        {
            p.Log.EntityId = p.Entity.Id.ToString(CultureInfo.InvariantCulture);
            return p.Log;
        });

    private static void BumpVersion(EntityEntry<AuditableEntity> entry, DateTime now, ICurrentUser user)
    {
        entry.Entity.UpdatedAtUtc = now;
        entry.Entity.UpdatedByUserId = user.UserId;
        // OriginalValue stays as loaded (or as sent back by the client), so EF's
        // "WHERE version = @original" check detects a concurrent edit.
        var version = entry.Property(e => e.Version);
        version.CurrentValue = version.OriginalValue + 1;
    }

    private static IEnumerable<PropertyEntry> AuditedProperties(EntityEntry entry) =>
        entry.Properties.Where(p =>
            !BookkeepingProperties.Contains(p.Metadata.Name)
            && p.Metadata.PropertyInfo is { } info
            && !NotAuditedCache.GetOrAdd(info, i => i.IsDefined(typeof(NotAuditedAttribute))));
}
