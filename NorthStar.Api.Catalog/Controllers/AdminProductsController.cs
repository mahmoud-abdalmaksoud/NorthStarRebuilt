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

[Route("api/catalog/admin/products")]
[Authorize(Policy = AuthPolicies.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminProductsController(ISender sender) : CatalogController
{
    public const string DetailRoute = "Catalog.Admin.ProductDetails";

    [HttpGet]
    [ProducesResponseType<PagedResult<ProductSummaryDto>>(200)]
    public async Task<IActionResult> List([FromQuery] AdminProductListRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ListAdminProducts(request.ToSearch(), request.IsActive), cancellationToken));

    [HttpGet("{productId:guid}", Name = DetailRoute)]
    [ProductEtag]
    [ProducesResponseType<ProductDetailsDto>(200)]
    public async Task<IActionResult> Get(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetAdminProduct(productId), cancellationToken), value => value.Version);

    [HttpGet("{productId:guid}/reviews")]
    [ProducesResponseType<ProductReviewsDto>(200)]
    public async Task<IActionResult> Reviews(Guid productId, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Respond(await sender.Send(new ListAdminProductReviews(productId, page, pageSize), cancellationToken));

    [HttpPost]
    [ProductEtag]
    [ProducesResponseType<ProductMutationResult>(201)]
    public async Task<IActionResult> Create([FromBody] CreateProductRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateProduct(request.Name, request.Description, request.SKU,
            request.BasePrice, request.DiscountPrice, request.IsFeatured, request.BrandId, request.CategoryId), cancellationToken);
        if (!result.IsSuccess) return Respond(result);
        SetEtag(result.Value.Version);
        return CreatedAtRoute(DetailRoute, new { productId = result.Value.ProductId }, result.Value);
    }

    [HttpPut("{productId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Update(Guid productId, [FromBody] UpdateProductRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new UpdateProduct(productId, ExpectedVersion, request.Name, request.Description,
            request.SKU, request.BasePrice, request.DiscountPrice, request.IsFeatured, request.BrandId, request.CategoryId), cancellationToken));

    [HttpPut("{productId:guid}/status")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Status(Guid productId, [FromBody] StatusRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(request.IsActive
            ? await sender.Send(new ActivateProduct(productId, ExpectedVersion), cancellationToken)
            : await sender.Send(new DeactivateProduct(productId, ExpectedVersion), cancellationToken));

    [HttpDelete("{productId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Delete(Guid productId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new SoftDeleteProduct(productId, ExpectedVersion), cancellationToken));

    [HttpPost("{productId:guid}/reviews")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> AddReview(Guid productId, [FromBody] AddReviewRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new AddProductReview(productId, ExpectedVersion, request.UserId,
            request.Rating, request.Comment), cancellationToken));

    [HttpDelete("{productId:guid}/reviews/{reviewId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> RemoveReview(Guid productId, Guid reviewId,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new RemoveProductReview(productId, ExpectedVersion, reviewId), cancellationToken));
}

