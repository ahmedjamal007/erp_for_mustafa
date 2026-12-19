using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Sales;

internal sealed class PosDraftConfiguration : IEntityTypeConfiguration<PosDraft>
{
    public void Configure(EntityTypeBuilder<PosDraft> builder)
    {
        builder.Property(d => d.Notes).HasMaxLength(PosDraft.NotesMaxLength);
        builder.Property(d => d.Version).IsConcurrencyToken();
        builder.HasIndex(d => new { d.OwnerUserId, d.ConfirmedInvoiceId });
        builder.HasIndex(d => d.ConfirmedInvoiceId).IsUnique();
        builder.HasIndex(d => d.PendingAtUtc);
        builder.Ignore(d => d.IsPending);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.PendingByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(d => d.Lines).WithOne().HasForeignKey(l => l.PosDraftId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(d => d.Payments).WithOne().HasForeignKey(p => p.PosDraftId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        // A customer without invoices can still be deleted: its drafts simply lose the customer.
        builder.HasOne<Customer>().WithMany().HasForeignKey(d => d.CustomerId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PosDraftLineConfiguration : IEntityTypeConfiguration<PosDraftLine>
{
    public void Configure(EntityTypeBuilder<PosDraftLine> builder)
    {
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PosDraftPaymentConfiguration : IEntityTypeConfiguration<PosDraftPayment>
{
    public void Configure(EntityTypeBuilder<PosDraftPayment> builder)
    {
        builder.Property(p => p.ChequeNo).HasMaxLength(PosDraftPayment.ReferenceMaxLength);
        builder.Property(p => p.TransactionNo).HasMaxLength(PosDraftPayment.ReferenceMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(PosDraftPayment.NotesMaxLength);
    }
}

internal sealed class SalesInvoiceConfiguration : IEntityTypeConfiguration<SalesInvoice>
{
    public void Configure(EntityTypeBuilder<SalesInvoice> builder)
    {
        builder.Property(i => i.InvoiceNo).HasMaxLength(SalesInvoice.InvoiceNoMaxLength).IsRequired();
        builder.Property(i => i.AmountInWords).HasMaxLength(SalesInvoice.WordsMaxLength).IsRequired();
        builder.Property(i => i.Notes).HasMaxLength(SalesInvoice.NotesMaxLength);
        builder.HasIndex(i => i.InvoiceNo).IsUnique();
        builder.HasIndex(i => i.DraftId).IsUnique(); // confirmation runs once per draft
        builder.HasIndex(i => i.ConfirmedAtUtc);
        builder.HasIndex(i => new { i.CustomerId, i.ConfirmedAtUtc });
        builder.HasOne<Customer>().WithMany().HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.CashierUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Payments).WithOne().HasForeignKey(p => p.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SalesInvoiceLineConfiguration : IEntityTypeConfiguration<SalesInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLine> builder)
    {
        builder.Property(l => l.ProductCode).HasMaxLength(Product.CodeMaxLength).IsRequired();
        builder.Property(l => l.ProductNameAr).HasMaxLength(Product.NameMaxLength).IsRequired();
        builder.Property(l => l.ProductNameEn).HasMaxLength(Product.NameMaxLength);
        builder.Property(l => l.BatchNo).HasMaxLength(StockBatch.BatchNoMaxLength).IsRequired();
        // Products and batches on a sale are never deleted (plan 06 I22).
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.ProductId, l.SalesInvoiceId });
    }
}

internal sealed class SalesInvoicePaymentConfiguration : IEntityTypeConfiguration<SalesInvoicePayment>
{
    public void Configure(EntityTypeBuilder<SalesInvoicePayment> builder)
    {
        builder.Property(p => p.ChequeNo).HasMaxLength(PosDraftPayment.ReferenceMaxLength);
        builder.Property(p => p.TransactionNo).HasMaxLength(PosDraftPayment.ReferenceMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(PosDraftPayment.NotesMaxLength);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(p => p.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Bank>().WithMany().HasForeignKey(p => p.BankId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Plan 14: sales returns, linked to the invoice; the invoice itself is never changed.</summary>
internal sealed class SalesReturnConfiguration : IEntityTypeConfiguration<SalesReturn>
{
    public void Configure(EntityTypeBuilder<SalesReturn> builder)
    {
        builder.Property(r => r.ReturnNo).HasMaxLength(SalesReturn.ReturnNoMaxLength).IsRequired();
        builder.Property(r => r.Reason).HasMaxLength(SalesReturn.ReasonMaxLength);
        builder.HasIndex(r => r.ReturnNo).IsUnique();
        builder.HasIndex(r => r.RequestId).IsUnique(); // the same request saves once
        builder.HasIndex(r => r.SalesInvoiceId);
        builder.HasIndex(r => r.ReturnedAtUtc);
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(r => r.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.SalesReturnId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SalesReturnLineConfiguration : IEntityTypeConfiguration<SalesReturnLine>
{
    public void Configure(EntityTypeBuilder<SalesReturnLine> builder)
    {
        builder.HasOne<SalesInvoiceLine>().WithMany().HasForeignKey(l => l.SalesInvoiceLineId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.SalesInvoiceLineId, l.SalesReturnId });
    }
}
