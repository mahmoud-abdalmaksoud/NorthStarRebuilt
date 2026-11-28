using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.EventHandlers;

/// <summary>
/// Reacts to Catalog lifecycle events without coupling Catalog to Inventory.
/// Releases active unfulfilled reservations for soft-deleted products or removed variants while preserving
/// all historical InventoryItems and immutable StockMovements for auditability.
/// </summary>
public sealed class CatalogLifecycleEventHandlers(
    IStockReservationRepository reservations,
    ISender sender,
    ILogger<CatalogLifecycleEventHandlers> logger)
    : INotificationHandler<ProductSoftDeletedIntegrationEvent>,
      INotificationHandler<ProductVariantRemovedIntegrationEvent>,
      INotificationHandler<ProductDeactivatedIntegrationEvent>
{
    public Task Handle(ProductSoftDeletedIntegrationEvent notification, CancellationToken cancellationToken) =>
        ReleaseActiveReservationsAsync(
            notification.ProductId,
            productVariantId: null,
            $"Product {notification.ProductId} was soft-deleted in catalog.",
            cancellationToken);

    public Task Handle(ProductVariantRemovedIntegrationEvent notification, CancellationToken cancellationToken) =>
        ReleaseActiveReservationsAsync(
            notification.ProductId,
            notification.VariantId,
            $"Variant {notification.VariantId} of product {notification.ProductId} was removed in catalog.",
            cancellationToken);

    public Task Handle(ProductDeactivatedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        // Existing stock and active reservations remain intact; storefront and cart block new purchases via Catalog IsActive.
        logger.LogInformation("Catalog product {ProductId} deactivated at {OccurredAt}.", notification.ProductId, notification.OccurredAt);
        return Task.CompletedTask;
    }

    private async Task ReleaseActiveReservationsAsync(
        Guid productId, Guid? productVariantId, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var activeIds = await reservations.GetActiveReservationIdsByProductAsync(productId, productVariantId, cancellationToken);
            foreach (var reservationId in activeIds)
            {
                var result = await sender.Send(
                    new ReleaseReservationCommand(reservationId.Value, reason, StockActor.System.Value),
                    cancellationToken);

                if (!result.IsSuccess)
                {
                    logger.LogWarning(
                        "Failed to release reservation {ReservationId} after catalog change for product {ProductId}: {Errors}",
                        reservationId.Value, productId, string.Join("; ", result.Errors.Select(e => e.Code)));
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Never fail Catalog's already-committed operation across module boundaries.
            logger.LogWarning(exception,
                "Inventory could not process catalog lifecycle event for product {ProductId} (variant {VariantId}).",
                productId, productVariantId);
        }
    }
}
