using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Treasury;

internal sealed class CashBoxConfiguration : IEntityTypeConfiguration<CashBox>
{
    public void Configure(EntityTypeBuilder<CashBox> builder)
    {
        builder.Property(c => c.Name).HasMaxLength(CashBox.NameMaxLength).IsRequired();
        builder.Property(c => c.Id).ValueGeneratedNever();
    }
}

internal sealed class BankAccountConfiguration : IEntityTypeConfiguration<BankAccount>
{
    public void Configure(EntityTypeBuilder<BankAccount> builder)
    {
        builder.Property(a => a.BankName).HasMaxLength(BankAccount.BankNameMaxLength).IsRequired();
        builder.Property(a => a.AccountHolder).HasMaxLength(BankAccount.HolderMaxLength).IsRequired();
        builder.Property(a => a.AccountNumber).HasMaxLength(BankAccount.NumberMaxLength).IsRequired();
        builder.Property(a => a.Branch).HasMaxLength(BankAccount.BranchMaxLength);
        builder.Property(a => a.Notes).HasMaxLength(BankAccount.NotesMaxLength);
        builder.Ignore(a => a.Display);
        builder.HasIndex(a => new { a.BankName, a.AccountNumber }).IsUnique();
    }
}

internal sealed class BankConfiguration : IEntityTypeConfiguration<Bank>
{
    public void Configure(EntityTypeBuilder<Bank> builder)
    {
        builder.Property(b => b.NameAr).HasMaxLength(Bank.NameMaxLength).IsRequired();
        builder.Property(b => b.NameEn).HasMaxLength(Bank.NameMaxLength);
        builder.HasIndex(b => b.NameAr).IsUnique();
    }
}

internal sealed class TreasuryMovementConfiguration : IEntityTypeConfiguration<TreasuryMovement>
{
    public void Configure(EntityTypeBuilder<TreasuryMovement> builder)
    {
        builder.Property(m => m.DocumentNumber).HasMaxLength(TreasuryMovement.DocumentNumberMaxLength).IsRequired();
        builder.Property(m => m.Description).HasMaxLength(TreasuryMovement.DescriptionMaxLength);
        // One row per document per account: a document posts only once.
        builder.HasIndex(m => new { m.Type, m.SourceId, m.AccountKind, m.AccountId }).IsUnique();
        builder.HasIndex(m => new { m.AccountKind, m.AccountId, m.OccurredAtUtc });
    }
}

internal sealed class IncomingChequeConfiguration : IEntityTypeConfiguration<IncomingCheque>
{
    public void Configure(EntityTypeBuilder<IncomingCheque> builder)
    {
        builder.Property(c => c.ChequeNo).HasMaxLength(IncomingCheque.ChequeNoMaxLength).IsRequired();
        builder.Property(c => c.TransactionNo).HasMaxLength(IncomingCheque.TransactionNoMaxLength).IsRequired();
        builder.Property(c => c.Notes).HasMaxLength(IncomingCheque.NotesMaxLength);
        // R7: a cheque number is unique per bank.
        builder.HasIndex(c => new { c.BankId, c.ChequeNo }).IsUnique();
        builder.HasIndex(c => c.ChequeDate);
        builder.HasIndex(c => c.Status);
        builder.HasOne<Bank>().WithMany().HasForeignKey(c => c.BankId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Customer>().WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(c => c.DepositBankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerPayment>().WithMany().HasForeignKey(c => c.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}
