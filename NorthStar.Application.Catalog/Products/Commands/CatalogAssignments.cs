using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record CatalogSelection(Brand? Brand, Category? Category);

public sealed class CatalogAssignments(IProductWriteRepository repository)
{
    public async Task<Result<CatalogSelection>> ResolveAsync(Product? current, Guid? brandId, Guid? categoryId,
        CancellationToken cancellationToken)
    {
        Brand? brand = null;
        Category? category = null;
        if (brandId.HasValue)
        {
            brand = current?.Brand?.Id.Value == brandId ? current.Brand :
                await repository.FindBrandAsync(BrandId.From(brandId.Value), cancellationToken);
            if (brand is null) return Result<CatalogSelection>.Failure(CatalogErrors.NotFound("Brand"));
            if (!brand.IsActive && current?.Brand?.Id != brand.Id)
                return Result<CatalogSelection>.Failure(Error.Conflict("catalog.brand_inactive", "The selected brand is inactive.", "BrandId"));
        }

        if (categoryId.HasValue)
        {
            category = current?.Category?.Id.Value == categoryId ? current.Category :
                await repository.FindCategoryAsync(CategoryId.From(categoryId.Value), cancellationToken);
            if (category is null) return Result<CatalogSelection>.Failure(CatalogErrors.NotFound("Category"));
            if (!category.IsActive && current?.Category?.Id != category.Id)
                return Result<CatalogSelection>.Failure(Error.Conflict("catalog.category_inactive", "The selected category is inactive.", "CategoryId"));
        }

        return Result<CatalogSelection>.Success(new(brand, category));
    }
}
