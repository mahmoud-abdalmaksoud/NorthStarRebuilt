using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Persistence.Catalog.ReadModel;

internal sealed class CatalogReportingService(CatalogDbContext context) : ICatalogReportingService
{
    public async Task<CatalogMetricsSnapshot> GetMetricsAsync(int recentLimit = 5, CancellationToken cancellationToken = default)
    {
        var activeProducts = await context.Products.AsNoTracking().CountAsync(p => p.IsActive, cancellationToken);
        var inactiveProducts = await context.Products.AsNoTracking().CountAsync(p => !p.IsActive, cancellationToken);
        var deletedProducts = await context.Products.IgnoreQueryFilters().AsNoTracking().CountAsync(p => p.IsDeleted, cancellationToken);

        var totalCategories = await context.Categories.AsNoTracking().CountAsync(cancellationToken);
        var archivedCategories = await context.Categories.AsNoTracking().CountAsync(c => c.IsArchived, cancellationToken);
        var activeCategories = totalCategories - archivedCategories;
        var hiddenCategories = await context.Categories.AsNoTracking().CountAsync(c => !c.IsArchived && !c.IsVisible, cancellationToken);

        var recentRaw = await context.ProductRows.AsNoTracking()
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Take(Math.Clamp(recentLimit, 1, 20))
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.SKU,
                p.BasePrice,
                p.DiscountPrice,
                p.IsActive,
                p.CategoryId,
                p.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var categoryIds = recentRaw.Where(p => p.CategoryId.HasValue).Select(p => p.CategoryId!.Value).Distinct().ToArray();
        var categoryNames = categoryIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await context.CategoryRows.AsNoTracking()
                .Where(c => categoryIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var recent = recentRaw.Select(p => new RecentCatalogProductDto(
            p.Id,
            p.Name,
            p.SKU,
            p.BasePrice,
            p.DiscountPrice,
            p.IsActive,
            p.CategoryId.HasValue && categoryNames.TryGetValue(p.CategoryId.Value, out var catName) ? catName : null,
            DateTime.SpecifyKind(p.CreatedAt, DateTimeKind.Utc))).ToArray();

        return new CatalogMetricsSnapshot(
            TotalProducts: activeProducts + inactiveProducts,
            ActiveProducts: activeProducts,
            InactiveProducts: inactiveProducts,
            DeletedProducts: deletedProducts,
            ActiveCategories: activeCategories,
            HiddenCategories: hiddenCategories,
            ArchivedCategories: archivedCategories,
            RecentlyAddedProducts: recent);
    }

    public async Task<IReadOnlyList<SellableCatalogSkuDto>> GetSellableSkusAsync(CancellationToken cancellationToken = default)
    {
        var products = await context.ProductRows.AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Name)
            .ThenBy(p => p.SKU)
            .Select(p => new { p.Id, p.Name, p.SKU, p.CategoryId, p.IsActive })
            .ToListAsync(cancellationToken);

        if (products.Count == 0)
            return [];

        var productIds = products.Select(p => p.Id).ToArray();
        var variants = await context.VariantRows.AsNoTracking()
            .Where(v => productIds.Contains(v.ProductId))
            .Select(v => new { v.Id, v.ProductId, v.VariantSKU, v.Size, v.Color, v.StockQuantity, v.IsActive })
            .ToListAsync(cancellationToken);

        var categoryIds = products.Where(p => p.CategoryId.HasValue).Select(p => p.CategoryId!.Value).Distinct().ToArray();
        var categoryNames = categoryIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await context.CategoryRows.AsNoTracking()
                .Where(c => categoryIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var variantsByProduct = variants.GroupBy(v => v.ProductId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<SellableCatalogSkuDto>();

        foreach (var product in products)
        {
            var catName = product.CategoryId.HasValue && categoryNames.TryGetValue(product.CategoryId.Value, out var n) ? n : null;
            if (variantsByProduct.TryGetValue(product.Id, out var productVariants) && productVariants.Count > 0)
            {
                foreach (var v in productVariants.Where(v => v.IsActive).OrderBy(v => v.VariantSKU, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(new SellableCatalogSkuDto(
                        product.Id,
                        v.Id,
                        product.Name,
                        v.VariantSKU,
                        $"{v.Size} / {v.Color}",
                        product.CategoryId,
                        catName,
                        v.StockQuantity,
                        product.IsActive,
                        v.IsActive));
                }
            }
            else
            {
                result.Add(new SellableCatalogSkuDto(
                    product.Id,
                    null,
                    product.Name,
                    product.SKU,
                    null,
                    product.CategoryId,
                    catName,
                    0,
                    product.IsActive,
                    true));
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, RecentCatalogProductDto>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
            return new Dictionary<Guid, RecentCatalogProductDto>();

        var distinct = productIds.Distinct().ToArray();
        var products = await context.ProductRows.IgnoreQueryFilters().AsNoTracking()
            .Where(p => distinct.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.SKU,
                p.BasePrice,
                p.DiscountPrice,
                IsAvailable = p.IsActive && !p.IsDeleted,
                p.CategoryId,
                p.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var catIds = products.Where(p => p.CategoryId.HasValue).Select(p => p.CategoryId!.Value).Distinct().ToArray();
        var catNames = catIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await context.CategoryRows.AsNoTracking()
                .Where(c => catIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return products.ToDictionary(
            p => p.Id,
            p => new RecentCatalogProductDto(
                p.Id,
                p.Name,
                p.SKU,
                p.BasePrice,
                p.DiscountPrice,
                p.IsAvailable,
                p.CategoryId.HasValue && catNames.TryGetValue(p.CategoryId.Value, out var name) ? name : null,
                DateTime.SpecifyKind(p.CreatedAt, DateTimeKind.Utc)));
    }
}
