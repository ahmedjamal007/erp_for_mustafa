using MedicalTrading.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Notifications;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.Property(n => n.ValuesJson).HasMaxLength(4000);
        builder.Property(n => n.RequiredPermission).HasMaxLength(Notification.PermissionMaxLength);
        builder.Property(n => n.EntityType).HasMaxLength(Notification.EntityTypeMaxLength);
        builder.Property(n => n.DedupKey).HasMaxLength(Notification.DedupKeyMaxLength);
        builder.Property(n => n.ClosedNote).HasMaxLength(Notification.ClosedNoteMaxLength);
        builder.HasIndex(n => n.DedupKey).IsUnique(); // several NULLs are allowed by MySQL
        builder.HasIndex(n => n.TargetUserId);
        builder.HasIndex(n => n.RequiredPermission);
        builder.HasIndex(n => new { n.EntityType, n.EntityId });
        builder.HasIndex(n => new { n.Type, n.ClosedAtUtc });
    }
}

internal sealed class NotificationReadConfiguration : IEntityTypeConfiguration<NotificationRead>
{
    public void Configure(EntityTypeBuilder<NotificationRead> builder)
    {
        builder.HasKey(r => new { r.NotificationId, r.UserId });
        builder.HasOne<Notification>().WithMany().HasForeignKey(r => r.NotificationId).OnDelete(DeleteBehavior.Cascade);
    }
}
