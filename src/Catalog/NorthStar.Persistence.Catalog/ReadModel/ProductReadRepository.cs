using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
        if (search.MinPrice.HasValue)
        {
            var minPrice = search.MinPrice.Value;
            query = query.Where(product => (product.DiscountPrice ?? product.BasePrice) >= minPrice);
        }
        if (search.MaxPrice.HasValue)
        {
            var maxPrice = search.MaxPrice.Value;
            query = query.Where(product => (product.DiscountPrice ?? product.BasePrice) <= maxPrice);
        }
        if (search.InStockOnly == true)
        {
            var activeVariants = context.VariantRows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).AsNoTracking();
            query = query.Where(product => activeVariants.Any(v => v.ProductId == product.Id && v.IsActive && v.StockQuantity > 0));
        }
        if (!string.IsNullOrWhiteSpace(search.Color))
        {
            var colorFilter = search.Color.Trim();
            var activeVariants = context.VariantRows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).AsNoTracking();
            query = query.Where(product => activeVariants.Any(v => v.ProductId == product.Id && v.IsActive && v.Color == colorFilter));
        }
        if (scope == ProductReadScope.Admin && isActive.HasValue) query = query.Where(product => product.IsActive == isActive);

        var count = await query.CountAsync(cancellationToken);
        if (count == 0)
            return new([], search.Page, search.PageSize, 0);

        var orderedQuery = searchTerm is null
            ? Sort(query, search)
            : query.OrderByDescending(ProductSearchRanking.BuildScore(searchTerm));
        var page = orderedQuery.ThenBy(product => product.Id)
            .Skip(checked((search.Page - 1) * search.PageSize)).Take(search.PageSize);
        // The parent page query already enforces product visibility/soft-deletion for the active scope.
        var images = context.ImageRows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).AsNoTracking();
        var variants = context.VariantRows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).AsNoTracking();
        var rows = await (
            from product in page
            join brand in context.BrandRows.AsNoTracking() on product.BrandId equals (Guid?)brand.Id into brands
            from brand in brands.DefaultIfEmpty()
            join category in context.CategoryRows.AsNoTracking() on product.CategoryId equals (Guid?)category.Id into categories
            from category in categories.DefaultIfEmpty()
            select new SummaryRow
            {
                Id = product.Id, Name = product.Name, SKU = product.SKU, BasePrice = product.BasePrice,
                DiscountPrice = product.DiscountPrice, IsActive = product.IsActive, IsFeatured = product.IsFeatured,
                AverageRating = product.AverageRating, RowVersion = product.RowVersion,
                BrandId = product.BrandId, BrandName = brand!.Name, CategoryId = product.CategoryId,
                CategoryName = category!.Name, CreatedAt = product.CreatedAt, DeletedAt = product.DeletedAt,
                MainImageUrl = images
                    .Where(image => image.ProductId == product.Id)
                    .OrderByDescending(image => image.IsMain)
                    .ThenBy(image => image.SortOrder)
                    .ThenBy(image => image.Id)
                    .Select(image => image.ImageUrl)
                    .FirstOrDefault(),
                IsInStock = variants.Any(variant =>
                    variant.ProductId == product.Id &&
                    variant.IsActive &&
                    variant.StockQuantity > 0)
            }).ToListAsync(cancellationToken);

        return new(rows.Select(row => new ProductSummaryDto(row.Id, row.Name, row.SKU, row.BasePrice, row.DiscountPrice,
            row.IsActive, row.IsFeatured, row.AverageRating, Convert.ToBase64String(row.RowVersion),
            row.BrandId, row.BrandName, row.CategoryId, row.CategoryName, row.CreatedAt, row.DeletedAt,
            row.MainImageUrl, row.IsInStock)).ToArray(),
            search.Page, search.PageSize, count);
    }

    public async Task<ProductDetailsDto?> GetAsync(Guid id, ProductReadScope scope, CancellationToken cancellationToken)
    {
        var visibility = ProductVisibility(scope);
        var sql = $"""
            SELECT p.Id, p.Name, p.Description, p.SKU, p.BasePrice, p.DiscountPrice,
                   p.IsActive, p.IsFeatured, p.AverageRating, p.RowVersion, p.BrandId, p.CategoryId,
                   p.CreatedAt, p.UpdatedAt, p.DeletedAt
            FROM Products p WHERE p.Id = @Id AND {visibility};

            SELECT v.Id, v.Size, v.Color, v.VariantSKU, v.StockQuantity, v.PriceOverride, v.IsActive
            FROM ProductVariants v INNER JOIN Products p ON p.Id = v.ProductId
            WHERE p.Id = @Id AND {visibility} AND (@Browse = 0 OR v.IsActive = 1)
            ORDER BY v.Id;

            SELECT vi.ProductVariantId, vi.ProductImageId
            FROM ProductVariantImages vi INNER JOIN Products p ON p.Id = vi.ProductId
            WHERE p.Id = @Id AND {visibility};

            SELECT i.Id, i.ImageUrl, i.SortOrder, i.IsMain
            FROM ProductImages i INNER JOIN Products p ON p.Id = i.ProductId
            WHERE p.Id = @Id AND {visibility} ORDER BY i.SortOrder, i.Id;

            SELECT COUNT(*) FROM ProductReviews r INNER JOIN Products p ON p.Id = r.ProductId
            WHERE p.Id = @Id AND {visibility};

            SELECT b.Name AS BrandName, c.Name AS CategoryName
            FROM Products p
            LEFT JOIN Brands b ON b.Id = p.BrandId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            WHERE p.Id = @Id AND {visibility};
            """;
        // The context owns this connection; Dapper borrows it and enlists in its transaction.
        using var results = await context.Database.GetDbConnection().QueryMultipleAsync(
            Command(sql, new { Id = id, Browse = scope == ProductReadScope.Browse }, cancellationToken));
        var product = await results.ReadSingleOrDefaultAsync<ProductRow>();
        if (product is null) return null;

        var variantRows = await results.ReadAsync<VariantRow>();
        var links = (await results.ReadAsync<VariantImageRow>()).ToLookup(link => link.ProductVariantId);
        var images = (await results.ReadAsync<ProductImageDto>()).ToArray();
        var reviewCount = await results.ReadSingleAsync<int>();
        var names = await results.ReadSingleAsync<ProductLookupNames>();

        return new(product.Id, product.Name, product.Description, product.SKU, product.BasePrice, product.DiscountPrice,
            product.IsActive, product.IsFeatured, product.AverageRating, reviewCount, Convert.ToBase64String(product.RowVersion),
            product.BrandId, names.BrandName, product.CategoryId, names.CategoryName,
            Utc(product.CreatedAt), Utc(product.UpdatedAt), Utc(product.DeletedAt),
            images, variantRows.Select(row => new ProductVariantDto(row.Id, row.Size, row.Color, row.VariantSKU,
                row.StockQuantity, row.PriceOverride, row.IsActive,
                links[row.Id].Select(link => link.ProductImageId).Order().ToArray())).ToArray());
    }

    public async Task<ProductReviewsDto?> GetReviewsAsync(Guid productId, int page, int pageSize, ProductReadScope scope,
        CancellationToken cancellationToken)
    {
        var visibility = ProductVisibility(scope);
        var sql = $"""
            SELECT p.RowVersion FROM Products p WHERE p.Id = @Id AND {visibility};

            SELECT COUNT(*) FROM ProductReviews r INNER JOIN Products p ON p.Id = r.ProductId
            WHERE p.Id = @Id AND {visibility};

            SELECT r.Id, r.RatingValue AS Rating, r.Comment, r.CreatedAt,
                   CASE WHEN @Browse = 1 THEN NULL ELSE r.UserId END AS UserId
            FROM ProductReviews r INNER JOIN Products p ON p.Id = r.ProductId
            WHERE p.Id = @Id AND {visibility}
            ORDER BY r.CreatedAt DESC, r.Id
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;
        using var results = await context.Database.GetDbConnection().QueryMultipleAsync(
            Command(sql, new { Id = productId, Browse = scope == ProductReadScope.Browse,
                Offset = checked((page - 1) * pageSize), PageSize = pageSize }, cancellationToken));
        var version = await results.ReadSingleOrDefaultAsync<byte[]>();
        if (version is null) return null;
        var count = await results.ReadSingleAsync<int>();
        var reviews = (await results.ReadAsync<ProductReviewDto>())
            .Select(review => review with { CreatedAt = Utc(review.CreatedAt) }).ToArray();
        return new(productId, Convert.ToBase64String(version), new(reviews, page, pageSize, count));
    }

    public async Task<IReadOnlyList<BrandLookupDto>> ListBrandsAsync(CancellationToken cancellationToken) =>
        (await context.Database.GetDbConnection().QueryAsync<BrandLookupDto>(Command(
            "SELECT Id, Name FROM Brands WHERE IsActive = 1 ORDER BY Name, Id;",
            null, cancellationToken))).ToArray();

    public async Task<IReadOnlyList<CategoryLookupDto>> ListCategoriesAsync(CancellationToken cancellationToken)
    {
        var categories = await context.Database.GetDbConnection().QueryAsync<CategoryLookupDto>(Command(
            "SELECT Id, Name, ParentCategoryId FROM Categories WHERE IsActive = 1 AND IsArchived = 0 AND IsVisible = 1 ORDER BY Name, Id;",
            null, cancellationToken));
        return categories.ToArray();
    }

    private CommandDefinition Command(string sql, object? parameters, CancellationToken cancellationToken) =>
        new(sql, parameters, transaction: context.Database.CurrentTransaction?.GetDbTransaction(),
            commandTimeout: context.Database.GetCommandTimeout(), cancellationToken: cancellationToken);

    // Raw SQL bypasses EF query filters. Keep product visibility explicit for every result set.
    private static string ProductVisibility(ProductReadScope scope) => scope switch
    {
        ProductReadScope.Browse => "p.IsDeleted = 0 AND p.IsActive = 1",
        ProductReadScope.Admin => "p.IsDeleted = 0",
        ProductReadScope.Deleted => "p.IsDeleted = 1",
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;

    private sealed class ProductLookupNames
    {
        public string? BrandName { get; set; }
        public string? CategoryName { get; set; }
    }

    private IQueryable<ProductRow> Products(ProductReadScope scope)
    {
        // Bypass SoftDeletion query filters so correlated child subqueries (Images/Variants)
        // do not emit redundant EXISTS checks against Products; enforce product visibility explicitly here.
        var query = context.ProductRows.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).AsNoTracking();
        return scope switch
        {
            ProductReadScope.Browse => query.Where(row => !row.IsDeleted && row.IsActive),
            ProductReadScope.Admin => query.Where(row => !row.IsDeleted),
            ProductReadScope.Deleted => query.Where(row => row.IsDeleted),
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
    }

    private static IOrderedQueryable<ProductRow> Sort(IQueryable<ProductRow> query, ProductSearch search) => (search.Sort, search.Descending) switch
    {
        (ProductSort.Name, true) => query.OrderByDescending(row => row.Name),
        (ProductSort.Name, false) => query.OrderBy(row => row.Name),
        (ProductSort.SKU, true) => query.OrderByDescending(row => row.SKU),
        (ProductSort.SKU, false) => query.OrderBy(row => row.SKU),
        (ProductSort.BasePrice, true) => query.OrderByDescending(row => row.BasePrice),
        (ProductSort.BasePrice, false) => query.OrderBy(row => row.BasePrice),
        (ProductSort.AverageRating, true) => query.OrderByDescending(row => row.AverageRating),
        (ProductSort.AverageRating, false) => query.OrderBy(row => row.AverageRating),
        (ProductSort.CreatedAt, true) => query.OrderByDescending(row => row.CreatedAt),
        (ProductSort.CreatedAt, false) => query.OrderBy(row => row.CreatedAt),
        _ => throw new ArgumentOutOfRangeException(nameof(search), search.Sort, "Unsupported product sort option.")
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
        public string? MainImageUrl { get; init; }
        public bool IsInStock { get; init; }
    }
}
