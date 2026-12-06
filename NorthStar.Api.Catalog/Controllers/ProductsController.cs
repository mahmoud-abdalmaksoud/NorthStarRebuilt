using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Controllers;

[AllowAnonymous]
[Route("api/catalog/products")]
public sealed class ProductsController(ISender sender) : CatalogController
{
    [HttpGet]
    [EnableRateLimiting(AuthPolicies.CatalogSearchRateLimit)]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 60,
        VaryByQueryKeys = new[] { "*" })]
    [ProducesResponseType<PagedResult<ProductSummaryDto>>(200)]
    public async Task<IActionResult> Browse([FromQuery] ProductListRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new BrowseProducts(request.ToSearch()), cancellationToken));

    [HttpGet("{productId:guid}")]
    [ProductEtag]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 60)]
    [ProducesResponseType<ProductDetailsDto>(200)]
    public async Task<IActionResult> Get(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetProduct(productId), cancellationToken), value => value.Version);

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

