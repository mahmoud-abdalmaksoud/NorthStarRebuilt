using MediatR;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Application.Inventory.Contracts;

internal sealed class InventoryAvailabilityService(IInventoryReadRepository readRepository)
    : IInventoryAvailabilityService
{
    public Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        readRepository.GetBatchAvailabilityAsync(productIds, cancellationToken);

    public Task<ProductAvailabilityDto> GetProductAvailabilityAsync(
        Guid productId, CancellationToken cancellationToken) =>
        readRepository.GetProductAvailabilityAsync(productId, cancellationToken);
}

internal sealed class InventoryReservationService(ISender sender) : IInventoryReservationService
{
    public Task<Result<ReservationDto>> ReserveForOrderAsync(
        ReserveOrderStockRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var command = new ReserveStockCommand(
            request.OrderId,
            request.Items.Select(i => new ReserveStockLineCommand(i.ProductId, i.ProductVariantId, i.Quantity, i.WarehouseId)).ToArray(),
            request.ActorId,
            request.TimeToLive);
        return sender.Send(command, cancellationToken);
    }

    public Task<Result<ReservationDto>> FulfillReservationAsync(
        Guid reservationId, string actorId, CancellationToken cancellationToken) =>
        sender.Send(new FulfillReservationCommand(reservationId, actorId), cancellationToken);

    public Task<Result<ReservationDto>> ReleaseReservationAsync(
        Guid reservationId, string reason, string actorId, CancellationToken cancellationToken) =>
        sender.Send(new ReleaseReservationCommand(reservationId, reason, actorId), cancellationToken);

    public Task<Result<IReadOnlyList<ReservationDto>>> GetReservationsByOrderAsync(
        Guid orderId, CancellationToken cancellationToken) =>
        sender.Send(new GetReservationsByOrder(orderId), cancellationToken);
}
