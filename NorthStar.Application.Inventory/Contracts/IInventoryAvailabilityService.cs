using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Application.Inventory.Contracts;

public readonly record struct ProductStockKey(Guid ProductId, Guid? ProductVariantId);

public sealed record ProductStockAvailability(
    Guid ProductId,
    Guid? ProductVariantId,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    bool IsInStock,
    int? MaxSingleWarehouseAvailable = null)
{
    /// <summary>
    /// Maximum quantity currently fulfillable from a single active warehouse, matching
    /// single-warehouse reservation allocation rules. Falls back to <see cref="TotalAvailable"/>
    /// when a caller or test fixture does not populate per-warehouse maxima.
    /// </summary>
    public int FulfillableAvailable => MaxSingleWarehouseAvailable ?? TotalAvailable;
}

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
