using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Common.Contracts;

namespace NorthStar.Api.Catalog.Controllers;

[AllowAnonymous]
[Route("api/catalog/products")]
public sealed class ProductsController(ISender sender, IAuthoritativeStockReader? stockReader = null) : CatalogController
{
    private readonly IAuthoritativeStockReader _stockReader = stockReader ?? DisabledAuthoritativeStockReader.Instance;

    [HttpGet]
    [EnableRateLimiting(AuthPolicies.CatalogSearchRateLimit)]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 60,
        VaryByQueryKeys = new[] { "*" })]
    [ProducesResponseType<PagedResult<ProductSummaryDto>>(200)]
    public async Task<IActionResult> Browse([FromQuery] ProductListRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new BrowseProducts(request.ToSearch()), cancellationToken);
        if (!result.IsSuccess || !_stockReader.IsAuthoritativeEnabled || result.Value.Items.Count == 0)
            return Respond(result);

        var ids = result.Value.Items.Select(p => p.Id).ToArray();
        var stock = await _stockReader.GetFulfillableStockAsync(ids, cancellationToken);
        var adjusted = result.Value.Items.Select(item =>
        {
            var hasFulfillable = stock.Any(kv => kv.Key.ProductId == item.Id && kv.Value.FulfillableAvailable > 0);
            return item with { IsInStock = hasFulfillable };
        }).ToArray();

        return Ok(new PagedResult<ProductSummaryDto>(adjusted, result.Value.Page, result.Value.PageSize, result.Value.TotalCount));
    }

    [HttpGet("autocomplete")]
    [EnableRateLimiting(AuthPolicies.CatalogSearchRateLimit)]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 30,
        VaryByQueryKeys = new[] { "*" })]
    [ProducesResponseType<IReadOnlyList<Application.Catalog.Abstractions.ProductSuggestionDto>>(200)]
    public async Task<IActionResult> Autocomplete(
        [FromQuery] string? q,
        [FromQuery] int limit = 8,
        CancellationToken cancellationToken = default) =>
        Respond(await sender.Send(new AutocompleteProducts(q, limit), cancellationToken));

    [HttpGet("{productId:guid}")]
    [ProductEtag]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 60)]
    [ProducesResponseType<ProductDetailsDto>(200)]
    public async Task<IActionResult> Get(Guid productId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetProduct(productId), cancellationToken);
        if (!result.IsSuccess || !_stockReader.IsAuthoritativeEnabled)
            return Respond(result, value => value.Version);

        var stock = await _stockReader.GetFulfillableStockAsync([productId], cancellationToken);
        var updatedVariants = result.Value.Variants.Select(v =>
        {
            var avail = stock.TryGetValue(new AuthoritativeStockKey(productId, v.Id), out var entry)
                ? entry.FulfillableAvailable
                : 0;
            return v with { StockQuantity = avail };
        }).ToArray();

        var updated = result.Value with { Variants = updatedVariants };
        SetEtag(updated.Version);
        return Ok(updated);
    }

    [HttpGet("{productId:guid}/reviews")]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 60,
        VaryByQueryKeys = new[] { "*" })]
    [ProducesResponseType<ProductReviewsDto>(200)]
    public async Task<IActionResult> Reviews(Guid productId, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Respond(await sender.Send(new ListProductReviews(productId, page, pageSize), cancellationToken));
}
