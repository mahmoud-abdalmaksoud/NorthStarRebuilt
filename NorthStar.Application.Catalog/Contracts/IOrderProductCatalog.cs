namespace NorthStar.Application.Catalog.Contracts;

/// <summary>
/// Public read contract allowing the Orders module to retrieve authoritative product metadata,
/// variant attributes, SKUs, category attribution, and live pricing for checkout calculation and immutable order snapshots.
/// </summary>
public interface IOrderProductCatalog
{
    Task<IReadOnlyDictionary<Guid, OrderCatalogProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
}

public sealed record OrderCatalogProduct(
    Guid Id,
    string Name,
    string Sku,
    string? ImageUrl,
    bool IsActive,
    IReadOnlyList<OrderCatalogOffer> Offers,
    Guid? CategoryId = null,
    string? CategoryName = null);

public sealed record OrderCatalogOffer(
    Guid? VariantId,
    string? VariantSku,
    string? Size,
    string? Color,
    decimal UnitPrice,
    bool IsActive);
