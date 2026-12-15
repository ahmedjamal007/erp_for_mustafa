using System.Data;
using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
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

    public Task LockProductsAsync(IReadOnlyCollection<long> productIds, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || productIds.Count == 0)
            return Task.CompletedTask;
        RequireTransaction();
        var ids = productIds.Distinct().Order().ToList();
        var placeholders = string.Join(", ", ids.Select((_, i) => "{" + i.ToString(CultureInfo.InvariantCulture) + "}"));
        // Fixed order (by id) everywhere, so two operations never wait for each other in a circle.
        var sql = $"SELECT id FROM {Table<Product>()} WHERE id IN ({placeholders}) ORDER BY id FOR UPDATE";
        return db.Database.ExecuteSqlRawAsync(sql, ids.Cast<object>(), cancellationToken);
    }

    public Task LockSequenceAsync(string name, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
            return Task.CompletedTask;
        RequireTransaction();
        return db.Database.ExecuteSqlRawAsync($"SELECT id FROM {Table<NumberSequence>()} WHERE name = {{0}} FOR UPDATE", [name], cancellationToken);
    }

    private string Table<T>() =>
        "`" + (db.Model.FindEntityType(typeof(T))?.GetTableName() ?? throw new InvalidOperationException($"{typeof(T).Name} is not mapped.")) + "`";

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Row locks are only held inside a transaction: call IDbLocks.BeginAsync first.");
    }
}
