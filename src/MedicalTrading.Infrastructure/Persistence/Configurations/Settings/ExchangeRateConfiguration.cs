using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Settings;

internal sealed class ExchangeRateConfiguration : IEntityTypeConfiguration<ExchangeRate>
{
    public void Configure(EntityTypeBuilder<ExchangeRate> builder)
    {
        builder.Property(r => r.SdgPerUsd).HasPrecision(18, 4);
        builder.Property(r => r.Notes).HasMaxLength(ExchangeRate.NotesMaxLength);
        // "Current rate" and history are always read newest first.
        builder.HasIndex(r => r.EffectiveFromUtc);
    }
}
