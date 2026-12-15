using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MedicalTrading.Infrastructure.Persistence;

/// <summary>
/// Sends the "notifications changed" signal when the transaction that saved them commits (not before: a client checking
/// earlier would not see them yet), and drops it when the transaction rolls back.
/// </summary>
internal sealed class NotificationSignalInterceptor : DbTransactionInterceptor
{
    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as AppDbContext)?.PublishPendingSignal();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as AppDbContext)?.PublishPendingSignal();
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as AppDbContext)?.DiscardPendingSignal();

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as AppDbContext)?.DiscardPendingSignal();
        return Task.CompletedTask;
    }
}
