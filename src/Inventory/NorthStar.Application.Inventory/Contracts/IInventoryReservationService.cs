using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Application.Inventory.Contracts;

public sealed record ReserveOrderStockItemRequest(Guid ProductId, Guid? ProductVariantId, int Quantity, Guid? WarehouseId = null);

public sealed record ReserveOrderStockRequest(
    Guid OrderId,
    IReadOnlyList<ReserveOrderStockItemRequest> Items,
    string ActorId,
    TimeSpan? TimeToLive = null);

/// <summary>
/// Explicit public contract for the Order module to reserve, fulfill, release, and inspect order stock allocations.
/// </summary>
public interface IInventoryReservationService
{
    Task<Result<ReservationDto>> ReserveForOrderAsync(ReserveOrderStockRequest request, CancellationToken cancellationToken);
    Task<Result<ReservationDto>> FulfillReservationAsync(Guid reservationId, string actorId, CancellationToken cancellationToken);
    Task<Result<ReservationDto>> ReleaseReservationAsync(Guid reservationId, string reason, string actorId, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<ReservationDto>>> GetReservationsByOrderAsync(Guid orderId, CancellationToken cancellationToken);
}
