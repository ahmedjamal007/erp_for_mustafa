using MedicalTrading.Domain.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Customers;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.Property(c => c.Code).HasMaxLength(Customer.CodeMaxLength).IsRequired();
        builder.Property(c => c.Name).HasMaxLength(Customer.NameMaxLength).IsRequired();
        builder.Property(c => c.Mobile).HasMaxLength(Customer.PhoneMaxLength);
        builder.Property(c => c.Phone2).HasMaxLength(Customer.PhoneMaxLength);
        builder.Property(c => c.Address).HasMaxLength(Customer.AddressMaxLength);
        builder.Property(c => c.Notes).HasMaxLength(Customer.NotesMaxLength);
        builder.HasIndex(c => c.Code).IsUnique();
        builder.HasIndex(c => c.Name);
        builder.Property(c => c.MobileKey).HasMaxLength(Customer.PhoneMaxLength);
        builder.HasIndex(c => c.MobileKey).IsUnique(); // one customer per mobile (plan 09 C2); several customers without a mobile are fine
        builder.HasIndex(c => c.BalanceSdg);
    }
}

internal sealed class CustomerSettingsConfiguration : IEntityTypeConfiguration<CustomerSettings>
{
    public void Configure(EntityTypeBuilder<CustomerSettings> builder)
    {
        builder.ToTable("customer_settings"); // a single row
        builder.Property(s => s.Id).ValueGeneratedNever();
    }
}

internal sealed class CustomerLedgerEntryConfiguration : IEntityTypeConfiguration<CustomerLedgerEntry>
{
    public void Configure(EntityTypeBuilder<CustomerLedgerEntry> builder)
    {
        builder.Property(e => e.DocumentNumber).HasMaxLength(CustomerLedgerEntry.DocumentNumberMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(CustomerLedgerEntry.DescriptionMaxLength);
        // A document posts only once (plan 04 §1).
        builder.HasIndex(e => new { e.EntryType, e.SourceId }).IsUnique();
        builder.HasIndex(e => new { e.CustomerId, e.EntryDateUtc });
        builder.HasOne<Customer>().WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t => t.HasCheckConstraint("ck_customer_ledger_one_side",
            "(debit_sdg > 0 AND credit_sdg = 0) OR (credit_sdg > 0 AND debit_sdg = 0)"));
    }
}
