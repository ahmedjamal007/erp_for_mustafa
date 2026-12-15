using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MedicalTrading.Infrastructure.Persistence.Configurations.Inventory;

internal sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> builder)
    {
        builder.Property(c => c.NameAr).HasMaxLength(ProductCategory.NameMaxLength).IsRequired();
        builder.Property(c => c.NameEn).HasMaxLength(ProductCategory.NameMaxLength);
        builder.HasIndex(c => c.NameAr).IsUnique();
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.Property(p => p.Code).HasMaxLength(Product.CodeMaxLength).IsRequired();
        builder.Property(p => p.Barcode).HasMaxLength(Product.BarcodeMaxLength);
        builder.Property(p => p.NameAr).HasMaxLength(Product.NameMaxLength).IsRequired();
        builder.Property(p => p.NameEn).HasMaxLength(Product.NameMaxLength);
        builder.Property(p => p.Manufacturer).HasMaxLength(Product.ManufacturerMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(Product.NotesMaxLength);
        builder.HasIndex(p => p.Code).IsUnique();
        builder.HasIndex(p => p.Barcode).IsUnique(); // several NULLs are allowed by MySQL
        builder.HasIndex(p => p.NameAr);
        builder.HasOne(p => p.Category).WithMany().HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductPriceChangeConfiguration : IEntityTypeConfiguration<ProductPriceChange>
{
    public void Configure(EntityTypeBuilder<ProductPriceChange> builder)
    {
        builder.Property(c => c.Reason).HasMaxLength(ProductPriceChange.ReasonMaxLength);
        builder.HasOne<Product>().WithMany().HasForeignKey(c => c.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StockBatchConfiguration : IEntityTypeConfiguration<StockBatch>
{
    public void Configure(EntityTypeBuilder<StockBatch> builder)
    {
        builder.Property(b => b.BatchNo).HasMaxLength(StockBatch.BatchNoMaxLength).IsRequired();
        // Same product + batch number + expiry = same batch (plan 06 §2). BatchNo is "" (not NULL) when there is none.
        builder.HasIndex(b => new { b.ProductId, b.BatchNo, b.ExpiryDate }).IsUnique();
        builder.HasIndex(b => b.ExpiryDate);
        builder.HasOne(b => b.Product).WithMany(p => p.Batches).HasForeignKey(b => b.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t => t.HasCheckConstraint("ck_stock_batches_quantity_not_negative", "quantity_on_hand >= 0"));
    }
}

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.Property(m => m.DocumentType).HasMaxLength(30).IsRequired();
        builder.Property(m => m.DocumentNumber).HasMaxLength(StockMovement.DocumentNumberMaxLength);
        builder.HasIndex(m => new { m.ProductId, m.OccurredAtUtc });
        builder.HasIndex(m => new { m.DocumentType, m.DocumentId });
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(m => m.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StockReceiptConfiguration : IEntityTypeConfiguration<StockReceipt>
{
    public void Configure(EntityTypeBuilder<StockReceipt> builder)
    {
        builder.Property(r => r.Number).HasMaxLength(20).IsRequired();
        builder.Property(r => r.Notes).HasMaxLength(StockReceipt.NotesMaxLength);
        builder.HasIndex(r => r.Number).IsUnique();
        builder.HasIndex(r => r.RequestId).IsUnique();
        builder.HasIndex(r => r.ReceiptDate);
        builder.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.StockReceiptId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StockReceiptLineConfiguration : IEntityTypeConfiguration<StockReceiptLine>
{
    public void Configure(EntityTypeBuilder<StockReceiptLine> builder)
    {
        builder.Property(l => l.BatchNo).HasMaxLength(StockBatch.BatchNoMaxLength).IsRequired();
        builder.HasOne(l => l.Batch).WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StockAdjustmentConfiguration : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> builder)
    {
        builder.Property(a => a.Number).HasMaxLength(20).IsRequired();
        builder.Property(a => a.Notes).HasMaxLength(StockAdjustment.NoteMaxLength);
        builder.Property(a => a.DecisionNote).HasMaxLength(StockAdjustment.NoteMaxLength);
        builder.HasIndex(a => a.Number).IsUnique();
        builder.HasIndex(a => a.RequestId).IsUnique();
        builder.HasIndex(a => a.Status);
        builder.HasMany(a => a.Lines).WithOne().HasForeignKey(l => l.StockAdjustmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StockAdjustmentLineConfiguration : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> builder)
    {
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InventorySettingsConfiguration : IEntityTypeConfiguration<InventorySettings>
{
    public void Configure(EntityTypeBuilder<InventorySettings> builder)
    {
        builder.ToTable("InventorySettings"); // a single row
        builder.Property(s => s.Id).ValueGeneratedNever();
    }
}

internal sealed class NumberSequenceConfiguration : IEntityTypeConfiguration<NumberSequence>
{
    public void Configure(EntityTypeBuilder<NumberSequence> builder)
    {
        builder.Property(s => s.Name).HasMaxLength(NumberSequence.NameMaxLength).IsRequired();
        builder.HasIndex(s => s.Name).IsUnique();
        // Seeded so the row always exists to be locked (a missing row cannot be locked).
        builder.HasData(
            new NumberSequence { Id = 1, Name = NumberSequence.Product, NextValue = 1 },
            new NumberSequence { Id = 2, Name = NumberSequence.StockReceipt, NextValue = 1 },
            new NumberSequence { Id = 3, Name = NumberSequence.StockAdjustment, NextValue = 1 },
            new NumberSequence { Id = 4, Name = NumberSequence.Customer, NextValue = 1 });
    }
}
