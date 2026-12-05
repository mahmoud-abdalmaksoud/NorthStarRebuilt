using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using NorthStar.Api.Common;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Controllers;

[Route("api/catalog/admin/products/deleted")]
[Authorize(Policy = AuthPolicies.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeletedProductsController(ISender sender) : CatalogController
{
    [HttpGet]
    [ProducesResponseType<PagedResult<ProductSummaryDto>>(200)]
    public async Task<IActionResult> List([FromQuery] ProductListRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ListDeletedProducts(request.ToSearch()), cancellationToken));

    [HttpGet("{productId:guid}")]
    [ProductEtag]
    [ProducesResponseType<ProductDetailsDto>(200)]
    public async Task<IActionResult> Get(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetDeletedProduct(productId), cancellationToken), value => value.Version);

    [HttpGet("{productId:guid}/reviews")]
    [ProducesResponseType<ProductReviewsDto>(200)]
    public async Task<IActionResult> Reviews(Guid productId, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Respond(await sender.Send(new ListDeletedProductReviews(productId, page, pageSize), cancellationToken));

    [HttpPost("{productId:guid}/restore")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Restore(Guid productId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new RestoreProduct(productId, ExpectedVersion), cancellationToken));
}

