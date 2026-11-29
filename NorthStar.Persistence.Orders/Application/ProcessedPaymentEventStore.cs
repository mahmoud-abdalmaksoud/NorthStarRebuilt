using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class ProcessedPaymentEventStore(OrdersDbContext context) : IProcessedPaymentEventStore
{
    public Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken) =>
        context.ProcessedPaymentEvents.AsNoTracking()
            .AnyAsync(e => e.Provider == provider && e.ProviderEventId == providerEventId, cancellationToken);

    public void Stage(
        string provider,
        string providerEventId,
        string eventType,
        Guid? orderId,
        DateTime processedAt) =>
        context.ProcessedPaymentEvents.Add(new ProcessedPaymentEvent(provider, providerEventId, eventType, orderId, processedAt));

    public async Task<bool> TryRecordAsync(
        string provider,
        string providerEventId,
        string eventType,
        Guid? orderId,
        DateTime processedAt,
        CancellationToken cancellationToken)
    {
        context.ProcessedPaymentEvents.Add(new ProcessedPaymentEvent(provider, providerEventId, eventType, orderId, processedAt));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            return true;
        }
        catch (DbUpdateException exception) when (OrdersUnitOfWork.FindSqlException(exception) is { Number: 2601 or 2627 })
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }
}
