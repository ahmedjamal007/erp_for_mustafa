using Microsoft.EntityFrameworkCore.Storage;

namespace MedicalTrading.Application.Abstractions;

/// <summary>
/// Transactions and row locks for operations that check a value and then change it (stock, document numbers).
/// Implemented in Infrastructure with MySQL <c>SELECT … FOR UPDATE</c>; a no-op for databases without locks (tests).
/// </summary>
public interface IDbLocks
{
    /// <summary>
    /// Starts a READ COMMITTED transaction: after a lock is taken, every read sees the latest committed data
    /// (under REPEATABLE READ a read could return an older snapshot). Null when the database has no transactions.
    /// </summary>
    Task<IDbContextTransaction?> BeginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Locks the product rows, always in id order (no deadlocks). Every stock change of a product takes this lock first,
    /// so its batches cannot change underneath the operation.
    /// </summary>
    Task LockProductsAsync(IReadOnlyCollection<long> productIds, CancellationToken cancellationToken);

    /// <summary>Locks customer rows (id order) before their balance changes (plan 09 §3).</summary>
    Task LockCustomersAsync(IReadOnlyCollection<long> customerIds, CancellationToken cancellationToken);

    /// <summary>Locks a POS draft before it is saved or confirmed (exactly once, plan 10 §5).</summary>
    Task LockDraftAsync(long draftId, CancellationToken cancellationToken);

    /// <summary>Locks cash box rows (id order) before their balance changes.</summary>
    Task LockCashBoxesAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken);

    /// <summary>Locks company bank account rows (id order) before their balance changes.</summary>
    Task LockBankAccountsAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken);

    /// <summary>Locks supplier rows (id order): every change of a supplier's balance, invoices or payments takes this lock first.</summary>
    Task LockSuppliersAsync(IReadOnlyCollection<long> supplierIds, CancellationToken cancellationToken);

    /// <summary>Locks a number sequence row until the transaction ends.</summary>
    Task LockSequenceAsync(string name, CancellationToken cancellationToken);
}

/// <summary>
/// Tells connected clients that notifications changed, so they check at once instead of at their next 30-second check.
/// Called after the change is committed; carries no content (each client then reads what it may see).
/// </summary>
public interface INotificationSignal
{
    void Changed();

    /// <summary>Stock of these products changed (receipt, adjustment, sale, ...): open POS screens re-read it at once.</summary>
    void StockChanged(IReadOnlyCollection<long> productIds) { }
}

/// <summary>Tells connected clients that something they show changed (sent after the change is committed).</summary>
public interface ILiveEvents
{
    void Publish(string eventName);
}

/// <summary>Permission checks inside application services (e.g. whether to include buying prices in a result).</summary>
public interface IPermissionChecker
{
    Task<bool> HasAsync(string permission, CancellationToken cancellationToken = default);

    /// <summary>True when the current user holds the Administrator role.</summary>
    Task<bool> IsAdministratorAsync(CancellationToken cancellationToken = default);
}
