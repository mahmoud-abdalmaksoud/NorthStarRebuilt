using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record AutocompleteProducts(string? Query, int Limit = 8)
    : IQuery<IReadOnlyList<ProductSuggestionDto>>;

public sealed class AutocompleteProductsValidator : AbstractValidator<AutocompleteProducts>
{
    public AutocompleteProductsValidator()
    {
        RuleFor(request => request.Query).MaximumLength(200);
        RuleFor(request => request.Limit).InclusiveBetween(1, 20);
    }
}

public sealed class AutocompleteProductsHandler(
    IProductReadRepository reader,
    IProductSearchService? searchService = null,
    ILogger<AutocompleteProductsHandler>? logger = null)
    : IRequestHandler<AutocompleteProducts, Result<IReadOnlyList<ProductSuggestionDto>>>
{
    private readonly ILogger<AutocompleteProductsHandler> _logger =
        logger ?? NullLogger<AutocompleteProductsHandler>.Instance;

    public async Task<Result<IReadOnlyList<ProductSuggestionDto>>> Handle(
        AutocompleteProducts request,
        CancellationToken cancellationToken)
    {
        var trimmed = request.Query?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return Result<IReadOnlyList<ProductSuggestionDto>>.Success([]);

        if (searchService is { IsEnabled: true })
        {
            try
            {
                var suggestions = await searchService.AutocompleteAsync(trimmed, request.Limit, cancellationToken);
                if (suggestions is not null)
                    return Result<IReadOnlyList<ProductSuggestionDto>>.Success(suggestions);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Elasticsearch autocomplete failed for query '{Query}'; falling back to SQL.", trimmed);
            }
        }

        var fallback = await reader.ListAsync(
            new ProductSearch(Page: 1, PageSize: request.Limit, Search: trimmed),
            ProductReadScope.Browse,
            null,
            cancellationToken);

        var mapped = fallback.Items
            .Select(item => new ProductSuggestionDto(
                item.Id,
                item.Name,
                item.SKU,
                item.BasePrice,
                item.DiscountPrice,
                item.BrandName,
                item.CategoryName,
                item.MainImageUrl))
            .ToArray();

        return Result<IReadOnlyList<ProductSuggestionDto>>.Success(mapped);
    }
}
