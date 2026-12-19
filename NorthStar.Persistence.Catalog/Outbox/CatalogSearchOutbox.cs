using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Persistence.Catalog.Outbox;

internal sealed class CatalogSearchOutbox(
    CatalogDbContext context,
    TimeProvider? timeProvider = null) : ICatalogSearchOutbox
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public void EnqueueProductSync(Guid productId, string eventType, string reason, string? expectedVersion = null)
    {
        if (productId == Guid.Empty)
            return;

        var message = new CatalogSearchOutboxMessage(
            Guid.NewGuid(),
            productId,
            eventType,
            reason,
            expectedVersion,
            _timeProvider.GetUtcNow().UtcDateTime);

        context.SearchOutboxMessages.Add(message);
    }
}
