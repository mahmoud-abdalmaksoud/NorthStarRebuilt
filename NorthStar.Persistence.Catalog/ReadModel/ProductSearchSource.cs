using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Persistence.Catalog.ReadModel;

internal sealed class ProductSearchSource(CatalogDbContext context) : IProductSearchSource
{
    public async Task<IReadOnlyList<ProductIndexDocument>> GetAllActiveAsync(CancellationToken cancellationToken = default)
    {
        var products = await QueryActiveProducts(productId: null).ToListAsync(cancellationToken);
        return await HydrateAsync(products, cancellationToken);
    }

    public async Task<ProductIndexDocument?> GetActiveByIdAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var products = await QueryActiveProducts(productId).ToListAsync(cancellationToken);
        if (products.Count == 0)
            return null;

        var hydrated = await HydrateAsync(products, cancellationToken);
        return hydrated.Count > 0 ? hydrated[0] : null;
    }

    private IQueryable<BaseProductProjection> QueryActiveProducts(Guid? productId)
    {
        var products = context.ProductRows.AsNoTracking().Where(p => p.IsActive);
        if (productId.HasValue)
            products = products.Where(p => p.Id == productId.Value);

        var images = context.ImageRows.AsNoTracking();

        return from product in products
               join brand in context.BrandRows.AsNoTracking() on product.BrandId equals (Guid?)brand.Id into brands
               from brand in brands.DefaultIfEmpty()
               join category in context.CategoryRows.AsNoTracking() on product.CategoryId equals (Guid?)category.Id into categories
               from category in categories.DefaultIfEmpty()
               orderby product.CreatedAt descending, product.Id
               select new BaseProductProjection
               {
                   Id = product.Id,
                   Name = product.Name,
                   Description = product.Description,
                   SKU = product.SKU,
                   BasePrice = product.BasePrice,
                   DiscountPrice = product.DiscountPrice,
                   IsActive = product.IsActive,
                   IsFeatured = product.IsFeatured,
                   AverageRating = product.AverageRating,
                   RowVersion = product.RowVersion,
                   BrandId = product.BrandId,
                   BrandName = brand != null ? brand.Name : null,
                   CategoryId = product.CategoryId,
                   CategoryName = category != null ? category.Name : null,
                   CreatedAt = product.CreatedAt,
                   DeletedAt = product.DeletedAt,
                   MainImageUrl = images
                       .Where(image => image.ProductId == product.Id)
                       .OrderByDescending(image => image.IsMain)
                       .ThenBy(image => image.SortOrder)
                       .ThenBy(image => image.Id)
                       .Select(image => image.ImageUrl)
                       .FirstOrDefault()
               };
    }

    private async Task<IReadOnlyList<ProductIndexDocument>> HydrateAsync(
        List<BaseProductProjection> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];

        var ids = rows.Select(r => r.Id).ToArray();
        var variants = await context.VariantRows
            .AsNoTracking()
            .Where(v => ids.Contains(v.ProductId) && v.IsActive)
            .Select(v => new { v.ProductId, v.Size, v.Color, v.StockQuantity })
            .ToListAsync(cancellationToken);

        var variantsByProduct = variants.ToLookup(v => v.ProductId);

        return rows.Select(row =>
        {
            var productVariants = variantsByProduct[row.Id].ToArray();
            var isInStock = productVariants.Any(v => v.StockQuantity > 0);
            var sizes = productVariants
                .Select(v => v.Size)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var colors = productVariants
                .Select(v => v.Color)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new ProductIndexDocument(
                row.Id,
                row.Name,
                row.Description ?? string.Empty,
                row.SKU,
                row.BasePrice,
                row.DiscountPrice,
                row.IsActive,
                row.IsFeatured,
                row.AverageRating,
                Convert.ToBase64String(row.RowVersion),
                row.BrandId,
                row.BrandName,
                row.CategoryId,
                row.CategoryName,
                DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
                row.DeletedAt.HasValue ? DateTime.SpecifyKind(row.DeletedAt.Value, DateTimeKind.Utc) : null,
                row.MainImageUrl,
                isInStock,
                sizes,
                colors);
        }).ToArray();
    }

    private sealed class BaseProductProjection
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = null!;
        public string? Description { get; init; }
        public string SKU { get; init; } = null!;
        public decimal BasePrice { get; init; }
        public decimal? DiscountPrice { get; init; }
        public bool IsActive { get; init; }
        public bool IsFeatured { get; init; }
        public decimal AverageRating { get; init; }
        public byte[] RowVersion { get; init; } = null!;
        public Guid? BrandId { get; init; }
        public string? BrandName { get; init; }
        public Guid? CategoryId { get; init; }
        public string? CategoryName { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? DeletedAt { get; init; }
        public string? MainImageUrl { get; init; }
    }
}
