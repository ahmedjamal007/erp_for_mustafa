using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Suppliers;

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> builder)
    {
        builder.Property(s => s.Code).HasMaxLength(Supplier.CodeMaxLength).IsRequired();
        builder.Property(s => s.Name).HasMaxLength(Supplier.NameMaxLength).IsRequired();
        builder.Property(s => s.Phone).HasMaxLength(Supplier.PhoneMaxLength);
        builder.Property(s => s.PhoneKey).HasMaxLength(Supplier.PhoneMaxLength);
        builder.Property(s => s.ContactPerson).HasMaxLength(Supplier.ContactMaxLength);
        builder.Property(s => s.Address).HasMaxLength(Supplier.AddressMaxLength);
        builder.Property(s => s.Notes).HasMaxLength(Supplier.NotesMaxLength);
        builder.HasIndex(s => s.Code).IsUnique();
        // P2: the name and the phone are unique (two users saving at once are caught here).
        builder.HasIndex(s => s.Name).IsUnique();
        builder.HasIndex(s => s.PhoneKey).IsUnique();
    }
}

internal sealed class SupplierSettingsConfiguration : IEntityTypeConfiguration<SupplierSettings>
{
    public void Configure(EntityTypeBuilder<SupplierSettings> builder) => builder.Property(s => s.Id).ValueGeneratedNever();
}

internal sealed class SupplierLedgerEntryConfiguration : IEntityTypeConfiguration<SupplierLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SupplierLedgerEntry> builder)
    {
        builder.Property(e => e.DocumentNumber).HasMaxLength(SupplierLedgerEntry.DocumentNumberMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(SupplierLedgerEntry.DescriptionMaxLength);
        builder.HasIndex(e => new { e.SupplierId, e.EntryDateUtc });
        builder.HasIndex(e => new { e.EntryType, e.SourceId });
        builder.HasOne<Supplier>().WithMany().HasForeignKey(e => e.SupplierId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PurchaseInvoiceConfiguration : IEntityTypeConfiguration<PurchaseInvoice>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoice> builder)
    {
        builder.Property(i => i.InvoiceNo).HasMaxLength(PurchaseInvoice.NumberMaxLength).IsRequired();
        builder.Property(i => i.SupplierInvoiceNo).HasMaxLength(PurchaseInvoice.SupplierInvoiceNoMaxLength).IsRequired();
        builder.Property(i => i.Notes).HasMaxLength(PurchaseInvoice.NotesMaxLength);
        builder.Ignore(i => i.Remaining);
        builder.HasIndex(i => i.InvoiceNo).IsUnique();
        builder.HasIndex(i => i.RequestId).IsUnique();
        // P3 (checked by the service among posted invoices; a cancelled one can be entered again).
        builder.HasIndex(i => new { i.SupplierId, i.SupplierInvoiceNo });
        builder.HasIndex(i => new { i.Status, i.DueDate });
        builder.HasIndex(i => i.InvoiceDate);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(i => i.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.PurchaseInvoiceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PurchaseInvoiceLineConfiguration : IEntityTypeConfiguration<PurchaseInvoiceLine>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoiceLine> builder)
    {
        builder.Property(l => l.BatchNo).HasMaxLength(StockBatch.BatchNoMaxLength).IsRequired();
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.ProductId, l.PurchaseInvoiceId });
    }
}

internal sealed class PurchaseAttachmentConfiguration : IEntityTypeConfiguration<PurchaseAttachment>
{
    public void Configure(EntityTypeBuilder<PurchaseAttachment> builder)
    {
        builder.Property(a => a.FileName).HasMaxLength(PurchaseAttachment.FileNameMaxLength).IsRequired();
        builder.Property(a => a.ContentType).HasMaxLength(PurchaseAttachment.ContentTypeMaxLength).IsRequired();
        // Up to 10 MB: MEDIUMBLOB on MySQL (BLOB stops at 64 KB).
        builder.Property(a => a.Content).HasColumnType("mediumblob").IsRequired();
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(a => a.PurchaseInvoiceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UploadedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class SupplierPaymentConfiguration : IEntityTypeConfiguration<SupplierPayment>
{
    public void Configure(EntityTypeBuilder<SupplierPayment> builder)
    {
        builder.Property(p => p.PaymentNo).HasMaxLength(SupplierPayment.NumberMaxLength).IsRequired();
        builder.Property(p => p.Notes).HasMaxLength(SupplierPayment.NotesMaxLength);
        builder.HasIndex(p => p.PaymentNo).IsUnique();
        builder.HasIndex(p => p.RequestId).IsUnique();
        builder.HasIndex(p => new { p.SupplierId, p.PaymentDate });
        builder.HasOne<Supplier>().WithMany().HasForeignKey(p => p.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(p => p.PurchaseInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Parts).WithOne().HasForeignKey(x => x.SupplierPaymentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Allocations).WithOne().HasForeignKey(a => a.SupplierPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SupplierPaymentPartConfiguration : IEntityTypeConfiguration<SupplierPaymentPart>
{
    public void Configure(EntityTypeBuilder<SupplierPaymentPart> builder)
    {
        builder.Property(p => p.ChequeNo).HasMaxLength(OutgoingCheque.ChequeNoMaxLength);
        builder.Property(p => p.TransactionNo).HasMaxLength(SupplierPaymentPart.ReferenceMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(SupplierPaymentPart.NotesMaxLength);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(p => p.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OutgoingCheque>().WithMany().HasForeignKey(p => p.OutgoingChequeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SupplierPaymentAllocationConfiguration : IEntityTypeConfiguration<SupplierPaymentAllocation>
{
    public void Configure(EntityTypeBuilder<SupplierPaymentAllocation> builder)
    {
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(a => a.PurchaseInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.PurchaseInvoiceId, a.SupplierPaymentId });
    }
}

internal sealed class OutgoingChequeConfiguration : IEntityTypeConfiguration<OutgoingCheque>
{
    public void Configure(EntityTypeBuilder<OutgoingCheque> builder)
    {
        builder.Property(c => c.ChequeNo).HasMaxLength(OutgoingCheque.ChequeNoMaxLength).IsRequired();
        builder.Property(c => c.Notes).HasMaxLength(OutgoingCheque.NotesMaxLength);
        // P10: our cheque numbers are unique per bank account.
        builder.HasIndex(c => new { c.BankAccountId, c.ChequeNo }).IsUnique();
        builder.HasIndex(c => new { c.Status, c.ChequeDate });
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(c => c.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(c => c.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SupplierPayment>().WithMany().HasForeignKey(c => c.SupplierPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CustomerPaymentConfiguration : IEntityTypeConfiguration<CustomerPayment>
{
    public void Configure(EntityTypeBuilder<CustomerPayment> builder)
    {
        builder.Property(p => p.PaymentNo).HasMaxLength(CustomerPayment.NumberMaxLength).IsRequired();
        builder.Property(p => p.AmountInWords).HasMaxLength(CustomerPayment.WordsMaxLength).IsRequired();
        builder.Property(p => p.Notes).HasMaxLength(CustomerPayment.NotesMaxLength);
        builder.HasIndex(p => p.PaymentNo).IsUnique();
        builder.HasIndex(p => p.RequestId).IsUnique();
        builder.HasIndex(p => new { p.CustomerId, p.PaidAtUtc });
        builder.HasOne<Customer>().WithMany().HasForeignKey(p => p.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Parts).WithOne().HasForeignKey(x => x.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CustomerPaymentPartConfiguration : IEntityTypeConfiguration<CustomerPaymentPart>
{
    public void Configure(EntityTypeBuilder<CustomerPaymentPart> builder)
    {
        builder.Property(p => p.ChequeNo).HasMaxLength(IncomingCheque.ChequeNoMaxLength);
        builder.Property(p => p.TransactionNo).HasMaxLength(CustomerPaymentPart.ReferenceMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(CustomerPaymentPart.NotesMaxLength);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(p => p.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Bank>().WithMany().HasForeignKey(p => p.BankId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<IncomingCheque>().WithMany().HasForeignKey(p => p.IncomingChequeId).OnDelete(DeleteBehavior.Restrict);
    }
}
