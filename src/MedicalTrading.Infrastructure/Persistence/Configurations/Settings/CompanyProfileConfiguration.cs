using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Settings;

internal sealed class CompanyProfileConfiguration : IEntityTypeConfiguration<CompanyProfile>
{
    public void Configure(EntityTypeBuilder<CompanyProfile> builder)
    {
        builder.ToTable("CompanyProfile"); // a single row: see CompanyProfile.SingletonId
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(CompanyProfile.NameMaxLength).IsRequired();
        builder.Property(p => p.AdditionalInfo).HasMaxLength(CompanyProfile.AdditionalInfoMaxLength);
        builder.Ignore(p => p.IsConfigured);

        builder.HasMany(p => p.Phones).WithOne().HasForeignKey(p => p.CompanyProfileId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(p => p.Locations).WithOne().HasForeignKey(l => l.CompanyProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CompanyPhoneConfiguration : IEntityTypeConfiguration<CompanyPhone>
{
    public void Configure(EntityTypeBuilder<CompanyPhone> builder)
    {
        builder.Property(p => p.Number).HasMaxLength(CompanyPhone.NumberMaxLength).IsRequired();
        builder.Property(p => p.Label).HasMaxLength(CompanyPhone.LabelMaxLength);
    }
}

internal sealed class CompanyLocationConfiguration : IEntityTypeConfiguration<CompanyLocation>
{
    public void Configure(EntityTypeBuilder<CompanyLocation> builder)
    {
        builder.Property(l => l.Label).HasMaxLength(CompanyLocation.LabelMaxLength);
        builder.Property(l => l.Address).HasMaxLength(CompanyLocation.AddressMaxLength).IsRequired();
    }
}

internal sealed class CompanyLogoConfiguration : IEntityTypeConfiguration<CompanyLogo>
{
    public void Configure(EntityTypeBuilder<CompanyLogo> builder)
    {
        // MEDIUMBLOB holds up to 16 MB; the application limits the logo to 1 MB.
        builder.Property(l => l.Content).HasColumnType("mediumblob").IsRequired();
        builder.Property(l => l.ContentType).HasMaxLength(50).IsRequired();
        builder.Property(l => l.Sha256).HasMaxLength(64).IsRequired();
        builder.HasIndex(l => l.CompanyProfileId).IsUnique();
        builder.HasOne<CompanyProfile>().WithOne().HasForeignKey<CompanyLogo>(l => l.CompanyProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}
