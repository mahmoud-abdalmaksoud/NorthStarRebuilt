using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Persistence.Catalog.ReadModel;

internal sealed class OrderProductCatalog(CatalogDbContext context) : IOrderProductCatalog
{
    public async Task<IReadOnlyDictionary<Guid, OrderCatalogProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
            return new Dictionary<Guid, OrderCatalogProduct>();

        var rows = await (
            from product in context.ProductRows
            where productIds.Contains(product.Id)
            join category in context.CategoryRows on product.CategoryId equals (Guid?)category.Id into cats
            from category in cats.DefaultIfEmpty()
            join variant in context.VariantRows on product.Id equals variant.ProductId into variants
            from variant in variants.DefaultIfEmpty()
            select new
            {
                product.Id,
                product.Name,
                product.SKU,
                product.IsActive,
                product.CategoryId,
                CategoryName = (string?)category.Name,
                ImageUrl = context.ImageRows.Where(image => image.ProductId == product.Id)
                    .OrderByDescending(image => image.IsMain).ThenBy(image => image.SortOrder).ThenBy(image => image.Id)
                    .Select(image => image.ImageUrl).FirstOrDefault(),
                VariantId = (Guid?)variant.Id,
                VariantSku = (string?)variant.VariantSKU,
                Size = (string?)variant.Size,
                Color = (string?)variant.Color,
                UnitPrice = variant.PriceOverride ?? product.DiscountPrice ?? product.BasePrice,
                OfferIsActive = (bool?)variant.IsActive ?? true
            }).ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => new { row.Id, row.Name, row.SKU, row.IsActive, row.ImageUrl, row.CategoryId, row.CategoryName })
            .ToDictionary(
                group => group.Key.Id,
                group => new OrderCatalogProduct(
                    group.Key.Id,
                    group.Key.Name,
                    group.Key.SKU,
                    group.Key.ImageUrl,
                    group.Key.IsActive,
                    group.Select(row => new OrderCatalogOffer(
                        row.VariantId,
                        row.VariantSku,
                        row.Size,
                        row.Color,
                        row.UnitPrice,
                        row.OfferIsActive)).ToArray(),
                    group.Key.CategoryId,
                    group.Key.CategoryName));
    }
}
