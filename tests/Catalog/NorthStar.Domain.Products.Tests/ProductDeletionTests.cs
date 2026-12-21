using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class ProductDeletionTests
{
    [Fact]
    public void Soft_delete_retains_children_and_blocks_normal_domain_mutation()
    {
        var product = CreateProduct();
        var variant = ProductVariant.Create(ProductVariantId.New(), product.Id, ProductVariantSize.From("Large"),
            ProductVariantColor.From("Blue"), ProductVariantSku.From("VARIANT"), ProductVariantStockQuantity.From(10));
        product.AddVariant(variant);
        var createdAt = product.CreatedAt;
        var before = DateTime.UtcNow;

        product.SoftDelete();

        Assert.True(product.IsDeleted);
        Assert.False(product.IsActive);
        Assert.Equal(createdAt, product.CreatedAt);
        Assert.NotNull(product.DeletedAt);
        Assert.InRange(product.DeletedAt.Value, before, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, product.DeletedAt.Value.Kind);
        Assert.Null(product.DeletedBy);
        Assert.Same(variant, Assert.Single(product.Variants));
        Assert.Equal(10, variant.StockQuantity.Value);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<InvalidOperationException>(() => product.Activate());
        Assert.Throws<InvalidOperationException>(() => product.ChangeName(ProductName.From("Changed")));
        Assert.Throws<InvalidOperationException>(() => product.RestockVariant(variant.Id, 1));
        Assert.Throws<InvalidOperationException>(() => product.RemoveVariant(variant.Id));
        Assert.Throws<InvalidOperationException>(() => product.SoftDelete());
        Assert.Equal(updatedAt, product.UpdatedAt);
        Assert.Equal("Product", product.Name.Value);
    }

    [Fact]
    public void Restore_clears_deletion_metadata_and_requires_explicit_activation()
    {
        var product = CreateProduct();
        product.SoftDelete();

        product.Restore();

        Assert.False(product.IsDeleted);
        Assert.False(product.IsActive);
        Assert.Null(product.DeletedAt);
        Assert.Null(product.DeletedBy);
        Assert.Throws<InvalidOperationException>(() => product.Restore());
        product.Activate();
        Assert.True(product.IsActive);
    }

    private static Product CreateProduct() => Product.Create(ProductId.New(), ProductName.From("Product"),
        default, ProductPrice.From(1), ProductSku.From("PRODUCT"));
}
