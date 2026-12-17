using System.Data;
using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MedicalTrading.Infrastructure.Persistence;

/// <summary>MySQL row locks (<c>SELECT … FOR UPDATE</c>) and READ COMMITTED transactions for stock changes.</summary>
internal sealed class DbLocks(AppDbContext db) : IDbLocks
{
    public async Task<IDbContextTransaction?> BeginAsync(CancellationToken cancellationToken)
    {
        // Tests (in-memory) have no transactions; a caller that already started one keeps ownership of it.
        if (!db.Database.IsRelational() || db.Database.CurrentTransaction is not null)
            return null;
        return await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
    }

    public Task LockProductsAsync(IReadOnlyCollection<long> productIds, CancellationToken cancellationToken) =>
        LockRowsAsync<Product>(productIds, cancellationToken);

    public Task LockCustomersAsync(IReadOnlyCollection<long> customerIds, CancellationToken cancellationToken) =>
        LockRowsAsync<Customer>(customerIds, cancellationToken);

    public Task LockDraftAsync(long draftId, CancellationToken cancellationToken) =>
        LockRowsAsync<PosDraft>([draftId], cancellationToken);

    public Task LockSuppliersAsync(IReadOnlyCollection<long> supplierIds, CancellationToken cancellationToken) =>
        LockRowsAsync<Domain.Suppliers.Supplier>(supplierIds, cancellationToken);

    public Task LockCashBoxesAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken) =>
        LockRowsAsync<CashBox>(ids, cancellationToken);

    public Task LockBankAccountsAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken) =>
        LockRowsAsync<BankAccount>(ids, cancellationToken);

    private Task LockRowsAsync<T>(IReadOnlyCollection<long> rowIds, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || rowIds.Count == 0)
            return Task.CompletedTask;
        RequireTransaction();
        var ids = rowIds.Distinct().Order().ToList();
        var placeholders = string.Join(", ", ids.Select((_, i) => "{" + i.ToString(CultureInfo.InvariantCulture) + "}"));
        // Fixed order (by id) everywhere, so two operations never wait for each other in a circle.
        var sql = $"SELECT id FROM {Table<T>()} WHERE id IN ({placeholders}) ORDER BY id FOR UPDATE";
        return db.Database.ExecuteSqlRawAsync(sql, ids.Cast<object>(), cancellationToken);
    }

    public Task LockSequenceAsync(string name, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
            return Task.CompletedTask;
        RequireTransaction();
        // The table name comes from the EF model; the sequence name is passed as a parameter.
        var sql = "SELECT id FROM " + Table<NumberSequence>() + " WHERE name = {0} FOR UPDATE";
        return db.Database.ExecuteSqlRawAsync(sql, [name], cancellationToken);
    }

    private string Table<T>() =>
        "`" + (db.Model.FindEntityType(typeof(T))?.GetTableName() ?? throw new InvalidOperationException($"{typeof(T).Name} is not mapped.")) + "`";

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Row locks are only held inside a transaction: call IDbLocks.BeginAsync first.");
    }
}
