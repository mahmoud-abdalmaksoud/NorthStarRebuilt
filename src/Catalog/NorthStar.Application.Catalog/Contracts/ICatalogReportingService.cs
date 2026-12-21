namespace NorthStar.Application.Catalog.Contracts;

public sealed record RecentCatalogProductDto(
    Guid Id,
    string Name,
    string Sku,
    decimal BasePrice,
    decimal? DiscountPrice,
    bool IsActive,
    string? CategoryName,
    DateTime CreatedAtUtc);

public sealed record SellableCatalogSkuDto(
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string Sku,
    string? VariantLabel,
    Guid? CategoryId,
    string? CategoryName,
    int LegacyCatalogStockQuantity,
    bool IsProductActive,
    bool IsOfferActive);

public sealed record CatalogMetricsSnapshot(
    int TotalProducts,
    int ActiveProducts,
    int InactiveProducts,
    int DeletedProducts,
    int ActiveCategories,
    int HiddenCategories,
    int ArchivedCategories,
    IReadOnlyList<RecentCatalogProductDto> RecentlyAddedProducts);

public interface ICatalogReportingService
{
    Task<CatalogMetricsSnapshot> GetMetricsAsync(int recentLimit = 5, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SellableCatalogSkuDto>> GetSellableSkusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, RecentCatalogProductDto>> GetProductsByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
}
