using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Application.Inventory.Contracts;

public readonly record struct ProductStockKey(Guid ProductId, Guid? ProductVariantId);

public sealed record ProductStockAvailability(
    Guid ProductId,
    Guid? ProductVariantId,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    bool IsInStock);

/// <summary>
/// Public read contract allowing Cart, Wishlist, and Order modules to query authoritative stock availability
/// across active warehouses without accessing Inventory's DbContext or internal repositories.
/// </summary>
public interface IInventoryAvailabilityService
{
    Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    Task<ProductAvailabilityDto> GetProductAvailabilityAsync(
        Guid productId, CancellationToken cancellationToken);
}
