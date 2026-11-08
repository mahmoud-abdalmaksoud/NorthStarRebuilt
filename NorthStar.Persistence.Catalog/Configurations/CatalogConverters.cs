using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

internal static class CatalogConverters
{
    internal static readonly ValueConverter<ProductId, Guid> ProductId = new(id => id.Value, value => global::NorthStar.Domain.Products.ValueObjects.ProductId.From(value));
    internal static readonly ValueConverter<ProductVariantId, Guid> VariantId = new(id => id.Value, value => ProductVariantId.From(value));
    internal static readonly ValueConverter<ProductImageId, Guid> ImageId = new(id => id.Value, value => ProductImageId.From(value));
    internal static readonly ValueConverter<ProductReviewId, Guid> ReviewId = new(id => id.Value, value => ProductReviewId.From(value));
    internal static readonly ValueConverter<BrandId, Guid> BrandId = new(id => id.Value, value => global::NorthStar.Domain.Products.ValueObjects.BrandId.From(value));
    internal static readonly ValueConverter<CategoryId, Guid> CategoryId = new(id => id.Value, value => global::NorthStar.Domain.Products.ValueObjects.CategoryId.From(value));
    internal static readonly ValueConverter<ProductPrice, decimal> Price = new(price => price.Value, value => ProductPrice.From(value));
    internal static readonly ValueConverter<DateTime, DateTime> UtcDateTime = new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
