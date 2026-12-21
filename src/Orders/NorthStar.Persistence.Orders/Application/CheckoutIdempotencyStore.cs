using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class CheckoutIdempotencyStore(OrdersDbContext context) : ICheckoutIdempotencyStore
{
    public async Task<IdempotencyClaimResult> TryAcquireAsync(
        string customerId,
        string idempotencyKey,
        string requestHash,
        DateTime utcNow,
        DateTime staleInProgressBeforeUtc,
        DateTime expiresAt,
        CancellationToken cancellationToken)
    {
        var existing = await context.CheckoutIdempotencyRecords
            .SingleOrDefaultAsync(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey, cancellationToken);

        if (existing is null)
        {
            var record = new CheckoutIdempotencyRecord(Guid.NewGuid(), customerId, idempotencyKey, requestHash, utcNow, expiresAt);
            context.CheckoutIdempotencyRecords.Add(record);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                context.ChangeTracker.Clear();
                return new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired);
            }
            catch (DbUpdateException exception) when (OrdersUnitOfWork.FindSqlException(exception) is { Number: 2601 or 2627 })
            {
                // Concurrent duplicate request inserted the same key first. Re-read cleanly.
                context.ChangeTracker.Clear();
                existing = await context.CheckoutIdempotencyRecords
                    .AsNoTracking()
                    .SingleOrDefaultAsync(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey, cancellationToken);

                if (existing is null)
                    return new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress);

                return ClassifyExisting(existing, requestHash, utcNow);
            }
        }

        // Expired completed record past retention window can be reclaimed cleanly with RowVersion protection.
        if (existing.Status == CheckoutIdempotencyStatus.Completed && existing.ExpiresAt <= utcNow)
        {
            existing.Reclaim(requestHash, utcNow, expiresAt);
            return await TryCommitReclaimAsync(cancellationToken);
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            context.ChangeTracker.Clear();
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.HashMismatch, existing.ToDto());
        }

        if (existing.Status == CheckoutIdempotencyStatus.Completed)
        {
            var dto = existing.ToDto();
            context.ChangeTracker.Clear();
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.Completed, dto);
        }

        if (existing.Status == CheckoutIdempotencyStatus.InProgress)
        {
            var lastActivity = existing.UpdatedAt ?? existing.CreatedAt;
            if (lastActivity > staleInProgressBeforeUtc)
            {
                var dto = existing.ToDto();
                context.ChangeTracker.Clear();
                return new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress, dto);
            }

            // Stale InProgress lease (e.g., after a process crash): reclaim safely via RowVersion concurrency token.
            existing.MarkInProgress(utcNow, expiresAt);
            return await TryCommitReclaimAsync(cancellationToken);
        }

        // Previous attempt failed cleanly; re-acquire for safe retry with matching payload hash.
        existing.MarkInProgress(utcNow, expiresAt);
        return await TryCommitReclaimAsync(cancellationToken);
    }

    public async Task StageCompletedAsync(
        string customerId,
        string idempotencyKey,
        Guid orderId,
        string responsePayload,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var record = await context.CheckoutIdempotencyRecords
            .SingleOrDefaultAsync(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey, cancellationToken);

        record?.MarkCompleted(orderId, responsePayload, utcNow);
    }

    public async Task MarkCompletedAsync(
        string customerId,
        string idempotencyKey,
        Guid orderId,
        string responsePayload,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var record = await context.CheckoutIdempotencyRecords
            .SingleOrDefaultAsync(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey, cancellationToken);

        if (record is null)
            return;

        record.MarkCompleted(orderId, responsePayload, utcNow);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

    public async Task MarkFailedAsync(
        string customerId,
        string idempotencyKey,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var record = await context.CheckoutIdempotencyRecords
            .SingleOrDefaultAsync(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey, cancellationToken);

        if (record is null || record.Status == CheckoutIdempotencyStatus.Completed)
        {
            context.ChangeTracker.Clear();
            return;
        }

        record.MarkFailed(utcNow);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

    private async Task<IdempotencyClaimResult> TryCommitReclaimAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired);
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress);
        }
    }

    private static IdempotencyClaimResult ClassifyExisting(
        CheckoutIdempotencyRecord existing, string requestHash, DateTime utcNow)
    {
        if (existing.Status == CheckoutIdempotencyStatus.Completed && existing.ExpiresAt <= utcNow)
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress, existing.ToDto());

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
            return new IdempotencyClaimResult(IdempotencyClaimOutcome.HashMismatch, existing.ToDto());

        return existing.Status == CheckoutIdempotencyStatus.Completed
            ? new IdempotencyClaimResult(IdempotencyClaimOutcome.Completed, existing.ToDto())
            : new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress, existing.ToDto());
    }
}
