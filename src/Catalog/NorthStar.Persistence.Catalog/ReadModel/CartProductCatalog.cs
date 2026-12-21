using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Persistence.Catalog.ReadModel;

internal sealed class CartProductCatalog(CatalogDbContext context) : ICartProductCatalog
{
    public async Task<IReadOnlyDictionary<Guid, CartProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
            return new Dictionary<Guid, CartProduct>();

        var rows = await (
            from product in context.ProductRows
            where productIds.Contains(product.Id)
            join variant in context.VariantRows on product.Id equals variant.ProductId into variants
            from variant in variants.DefaultIfEmpty()
            select new
            {
                product.Id,
                product.Name,
                product.IsActive,
                ImageUrl = context.ImageRows.Where(image => image.ProductId == product.Id)
                    .OrderByDescending(image => image.IsMain).ThenBy(image => image.SortOrder).ThenBy(image => image.Id)
                    .Select(image => image.ImageUrl).FirstOrDefault(),
                VariantId = (Guid?)variant.Id,
                UnitPrice = variant.PriceOverride ?? product.DiscountPrice ?? product.BasePrice,
                OfferIsActive = (bool?)variant.IsActive ?? true,
                StockQuantity = (int?)variant.StockQuantity,
                VariantSize = (string?)variant.Size,
                VariantColor = (string?)variant.Color
            }).ToListAsync(cancellationToken);

        return rows.GroupBy(row => new { row.Id, row.Name, row.IsActive, row.ImageUrl })
            .ToDictionary(group => group.Key.Id, group => new CartProduct(group.Key.Id, group.Key.Name,
                group.Key.ImageUrl, group.Key.IsActive, group.Select(row =>
                    new CartProductOffer(row.VariantId, row.UnitPrice, row.OfferIsActive, row.StockQuantity,
                        row.VariantSize, row.VariantColor)).ToArray()));
    }
}
