using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed class SkuAvailability(IProductWriteRepository repository)
{
    public async Task<Error?> ProductAsync(Product? product, ProductSku sku, CancellationToken cancellationToken)
    {
        if (product?.Variants.Any(variant => variant.VariantSKU.Value == sku.Value) == true ||
            await repository.ProductSkuExistsAsync(sku, product?.Id, cancellationToken))
            return Error.Conflict("catalog.product_sku_taken", "The product SKU is already in use.", "SKU");
        return null;
    }

    public async Task<Error?> VariantAsync(Product product, ProductVariantSku sku, ProductVariantId? exceptId,
        CancellationToken cancellationToken)
    {
        if (product.SKU.Value == sku.Value ||
            await repository.VariantSkuExistsAsync(sku, exceptId, cancellationToken))
            return Error.Conflict("catalog.variant_sku_taken", "The variant SKU is already in use.", "VariantSKU");
        return null;
    }
}

internal static class CommandResult
{
    internal static Result<Guid?> Ok(Guid? resourceId = null) => Result<Guid?>.Success(resourceId);
    internal static Result<Guid?> Missing(string resource) => Result<Guid?>.Failure(CatalogErrors.NotFound(resource));
}
