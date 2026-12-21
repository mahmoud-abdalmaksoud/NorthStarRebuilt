using FluentValidation;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed class ProductSearchValidator : AbstractValidator<ProductSearch>
{
    public ProductSearchValidator()
    {
        RuleFor(search => search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(search => search.PageSize).InclusiveBetween(1, 100);
        RuleFor(search => search.Search).MaximumLength(200);
        RuleFor(search => search.BrandId).Must(id => id is null || id != Guid.Empty);
        RuleFor(search => search.CategoryId).Must(id => id is null || id != Guid.Empty);
        RuleFor(search => search.Sort).IsInEnum();
        RuleFor(search => search.MinPrice).GreaterThanOrEqualTo(0m).When(search => search.MinPrice.HasValue);
        RuleFor(search => search.MaxPrice).GreaterThanOrEqualTo(0m).When(search => search.MaxPrice.HasValue);
        RuleFor(search => search.MaxPrice)
            .GreaterThanOrEqualTo(search => search.MinPrice!.Value)
            .When(search => search.MinPrice.HasValue && search.MaxPrice.HasValue);
        RuleFor(search => search.Color).MaximumLength(50);
    }
}

public abstract record ProductListQuery(ProductSearch Search) : IQuery<PagedResult<ProductSummaryDto>>;
public abstract class ProductListQueryValidator<T> : AbstractValidator<T> where T : ProductListQuery
{
    protected ProductListQueryValidator()
    {
        RuleFor(query => query.Search).NotNull().SetValidator(new ProductSearchValidator());
    }
}

public abstract record ProductDetailsQuery(Guid ProductId) : IQuery<ProductDetailsDto>;
public abstract class ProductDetailsQueryValidator<T> : AbstractValidator<T> where T : ProductDetailsQuery
{
    protected ProductDetailsQueryValidator() => RuleFor(query => query.ProductId).NotEmpty();
}

public abstract record ProductReviewsQuery(Guid ProductId, int Page, int PageSize) : IQuery<ProductReviewsDto>;
public abstract class ProductReviewsQueryValidator<T> : AbstractValidator<T> where T : ProductReviewsQuery
{
    protected ProductReviewsQueryValidator()
    {
        RuleFor(query => query.ProductId).NotEmpty();
        RuleFor(query => query.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(query => query.PageSize).InclusiveBetween(1, 100);
    }
}

internal static class QueryResult
{
    internal static Result<T> Found<T>(T? value) where T : class =>
        value is null ? Result<T>.Failure(CatalogErrors.NotFound("Product")) : Result<T>.Success(value);
}
