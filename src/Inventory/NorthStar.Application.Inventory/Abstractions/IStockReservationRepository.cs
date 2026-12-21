using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Abstractions;

public interface IStockReservationRepository
{
    Task<StockReservation?> GetForUpdateAsync(StockReservationId id, CancellationToken cancellationToken);
    Task<bool> HasActiveOrFulfilledForOrderAsync(Guid orderId, CancellationToken cancellationToken);
    Task<IReadOnlyList<StockReservationId>> GetExpiredActiveIdsAsync(DateTime utcNow, int batchSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<StockReservationId>> GetActiveReservationIdsByProductAsync(Guid productId, Guid? productVariantId, CancellationToken cancellationToken);
    void Add(StockReservation reservation);
}
