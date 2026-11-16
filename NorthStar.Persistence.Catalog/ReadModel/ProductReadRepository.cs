using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Persistence.Catalog.ReadModel.Search;

namespace NorthStar.Persistence.Catalog.ReadModel;

internal sealed class ProductReadRepository(CatalogDbContext context) : IProductReadRepository
{
    public async Task<PagedResult<ProductSummaryDto>> ListAsync(ProductSearch search, ProductReadScope scope,
        bool? isActive, CancellationToken cancellationToken)
    {
        var query = Products(scope);
        string? searchTerm = null;
        if (!string.IsNullOrWhiteSpace(search.Search))
        {
            searchTerm = search.Search.Trim();
            var skuTerm = searchTerm.ToUpperInvariant();
            query = query.Where(product => product.Name.Contains(searchTerm) ||
                product.SKU.Contains(skuTerm) ||
                (product.Description != null && product.Description.Contains(searchTerm)));
        }
        if (search.BrandId.HasValue) query = query.Where(product => product.BrandId == search.BrandId);
        if (search.CategoryId.HasValue) query = query.Where(product => product.CategoryId == search.CategoryId);
        if (search.IsFeatured.HasValue) query = query.Where(product => product.IsFeatured == search.IsFeatured);
        if (scope == ProductReadScope.Admin && isActive.HasValue) query = query.Where(product => product.IsActive == isActive);

        var count = await query.CountAsync(cancellationToken);
        var orderedQuery = searchTerm is null
            ? Sort(query, search)
            : query.OrderByDescending(ProductSearchRanking.BuildScore(searchTerm));
        var page = orderedQuery.ThenBy(product => product.Id)
            .Skip(checked((search.Page - 1) * search.PageSize)).Take(search.PageSize);
        var rows = await (
            from product in page
            join brand in context.BrandRows on product.BrandId equals (Guid?)brand.Id into brands
            from brand in brands.DefaultIfEmpty()
            join category in context.CategoryRows on product.CategoryId equals (Guid?)category.Id into categories
            from category in categories.DefaultIfEmpty()
            select new SummaryRow
            {
                Id = product.Id, Name = product.Name, SKU = product.SKU, BasePrice = product.BasePrice,
                DiscountPrice = product.DiscountPrice, IsActive = product.IsActive, IsFeatured = product.IsFeatured,
                AverageRating = product.AverageRating, RowVersion = product.RowVersion,
                BrandId = product.BrandId, BrandName = brand!.Name, CategoryId = product.CategoryId,
                CategoryName = category!.Name, CreatedAt = product.CreatedAt, DeletedAt = product.DeletedAt
            }).ToListAsync(cancellationToken);

        return new(rows.Select(row => new ProductSummaryDto(row.Id, row.Name, row.SKU, row.BasePrice, row.DiscountPrice,
            row.IsActive, row.IsFeatured, row.AverageRating, Convert.ToBase64String(row.RowVersion),
            row.BrandId, row.BrandName, row.CategoryId, row.CategoryName, row.CreatedAt, row.DeletedAt)).ToArray(),
            search.Page, search.PageSize, count);
    }

    public async Task<ProductDetailsDto?> GetAsync(Guid id, ProductReadScope scope, CancellationToken cancellationToken)
    {
        var product = await Products(scope).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (product is null) return null;

        var variants = Rows(context.VariantRows, scope).Where(row => row.ProductId == id);
        if (scope == ProductReadScope.Browse) variants = variants.Where(row => row.IsActive);
        var variantRows = await variants.OrderBy(row => row.Id).ToListAsync(cancellationToken);
        var links = await Rows(context.VariantImageRows, scope).Where(row => row.ProductId == id).ToListAsync(cancellationToken);
        var images = await Rows(context.ImageRows, scope).Where(row => row.ProductId == id)
            .OrderBy(row => row.SortOrder).ThenBy(row => row.Id)
            .Select(row => new ProductImageDto(row.Id, row.ImageUrl, row.SortOrder, row.IsMain)).ToListAsync(cancellationToken);
        var reviewCount = await Rows(context.ReviewRows, scope).CountAsync(row => row.ProductId == id, cancellationToken);
        var brandName = product.BrandId.HasValue
            ? await context.BrandRows.Where(row => row.Id == product.BrandId).Select(row => row.Name).SingleOrDefaultAsync(cancellationToken) : null;
        var categoryName = product.CategoryId.HasValue
            ? await context.CategoryRows.Where(row => row.Id == product.CategoryId).Select(row => row.Name).SingleOrDefaultAsync(cancellationToken) : null;

        return new(product.Id, product.Name, product.Description, product.SKU, product.BasePrice, product.DiscountPrice,
            product.IsActive, product.IsFeatured, product.AverageRating, reviewCount, Convert.ToBase64String(product.RowVersion),
            product.BrandId, brandName, product.CategoryId, categoryName, product.CreatedAt, product.UpdatedAt, product.DeletedAt,
            images, variantRows.Select(row => new ProductVariantDto(row.Id, row.Size, row.Color, row.VariantSKU,
                row.StockQuantity, row.PriceOverride, row.IsActive,
                links.Where(link => link.ProductVariantId == row.Id).Select(link => link.ProductImageId).Order().ToArray())).ToArray());
    }

    public async Task<ProductReviewsDto?> GetReviewsAsync(Guid productId, int page, int pageSize, ProductReadScope scope,
        CancellationToken cancellationToken)
    {
        var product = await Products(scope).SingleOrDefaultAsync(row => row.Id == productId, cancellationToken);
        if (product is null) return null;
        var query = Rows(context.ReviewRows, scope).Where(row => row.ProductId == productId);
        var count = await query.CountAsync(cancellationToken);
        var reviews = await query.OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id)
            .Skip(checked((page - 1) * pageSize)).Take(pageSize)
            .Select(row => new ProductReviewDto(row.Id, row.RatingValue, row.Comment, row.CreatedAt,
                scope == ProductReadScope.Browse ? null : row.UserId)).ToListAsync(cancellationToken);
        return new(productId, Convert.ToBase64String(product.RowVersion), new(reviews, page, pageSize, count));
    }

    public async Task<IReadOnlyList<BrandLookupDto>> ListBrandsAsync(CancellationToken cancellationToken) =>
        await context.BrandRows.Where(row => row.IsActive).OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new BrandLookupDto(row.Id, row.Name)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CategoryLookupDto>> ListCategoriesAsync(CancellationToken cancellationToken) =>
        await context.CategoryRows.Where(row => row.IsActive).OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new CategoryLookupDto(row.Id, row.Name, row.ParentCategoryId)).ToListAsync(cancellationToken);

    private IQueryable<ProductRow> Products(ProductReadScope scope)
    {
        var query = Rows(context.ProductRows, scope);
        return scope switch
        {
            ProductReadScope.Browse => query.Where(row => row.IsActive),
            ProductReadScope.Admin => query,
            ProductReadScope.Deleted => query.Where(row => row.IsDeleted),
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
    }

    private static IQueryable<T> Rows<T>(IQueryable<T> rows, ProductReadScope scope) where T : class =>
        scope == ProductReadScope.Deleted ? rows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]) : rows;

    private static IOrderedQueryable<ProductRow> Sort(IQueryable<ProductRow> query, ProductSearch search) => (search.Sort, search.Descending) switch
    {
        (ProductSort.Name, true) => query.OrderByDescending(row => row.Name),
        (ProductSort.Name, false) => query.OrderBy(row => row.Name),
        (ProductSort.SKU, true) => query.OrderByDescending(row => row.SKU),
        (ProductSort.SKU, false) => query.OrderBy(row => row.SKU),
        (ProductSort.BasePrice, true) => query.OrderByDescending(row => row.BasePrice),
        (ProductSort.BasePrice, false) => query.OrderBy(row => row.BasePrice),
        (ProductSort.CreatedAt, true) => query.OrderByDescending(row => row.CreatedAt),
        (ProductSort.CreatedAt, false) => query.OrderBy(row => row.CreatedAt),
        _ => throw new ArgumentOutOfRangeException(nameof(search.Sort))
    };

    private sealed class SummaryRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = null!;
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
    }
}
