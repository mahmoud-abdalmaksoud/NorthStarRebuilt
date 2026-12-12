using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Common.Auditing;

namespace NorthStar.Api.Catalog.Controllers;

[Route("api/catalog/admin/products")]
[Authorize(Policy = AuthPolicies.CatalogRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminProductsController(ISender sender, IAuditWriter auditWriter) : CatalogController
{
    public const string DetailRoute = "Catalog.Admin.ProductDetails";

    private string CurrentActorId => User.FindFirstValue(AuthPolicies.SubjectClaim) ?? "unknown";
    private string? CurrentDisplayName => User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim);
    private string? CurrentSessionId => User.FindFirstValue(AuthPolicies.SessionIdClaim);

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

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost("reindex")]
    [ProducesResponseType<Application.Catalog.Abstractions.ProductReindexResult>(200)]
    public async Task<IActionResult> Reindex(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ReindexProductSearch(), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "catalog.search_reindexed",
                EntityType: "SearchIndex",
                EntityId: result.Value.IndexName,
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?>
                {
                    ["aliasName"] = result.Value.AliasName,
                    ["indexedCount"] = result.Value.IndexedCount,
                    ["failedCount"] = result.Value.FailedCount
                }), cancellationToken);
        }
        return Respond(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost]
    [ProductEtag]
    [ProducesResponseType<ProductMutationResult>(201)]
    public async Task<IActionResult> Create([FromBody] CreateProductRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateProduct(request.Name, request.Description, request.SKU,
            request.BasePrice, request.DiscountPrice, request.IsFeatured, request.BrandId, request.CategoryId), cancellationToken);
        if (!result.IsSuccess) return Respond(result);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.product_created",
            EntityType: "Product",
            EntityId: result.Value.ProductId.ToString("D"),
            Result: "Succeeded",
            ActorId: CurrentActorId,
            ActorDisplayName: CurrentDisplayName,
            StaffSessionId: CurrentSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["name"] = request.Name,
                ["sku"] = request.SKU,
                ["basePrice"] = request.BasePrice,
                ["discountPrice"] = request.DiscountPrice,
                ["categoryId"] = request.CategoryId?.ToString("D")
            }), cancellationToken);

        SetEtag(result.Value.Version);
        return CreatedAtRoute(DetailRoute, new { productId = result.Value.ProductId }, result.Value);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPut("{productId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Update(Guid productId, [FromBody] UpdateProductRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new UpdateProduct(productId, ExpectedVersion, request.Name, request.Description,
            request.SKU, request.BasePrice, request.DiscountPrice, request.IsFeatured, request.BrandId, request.CategoryId), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "catalog.product_updated",
                EntityType: "Product",
                EntityId: productId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?>
                {
                    ["name"] = request.Name,
                    ["sku"] = request.SKU,
                    ["basePrice"] = request.BasePrice,
                    ["discountPrice"] = request.DiscountPrice,
                    ["categoryId"] = request.CategoryId?.ToString("D")
                }), cancellationToken);
        }
        return Mutation(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPut("{productId:guid}/status")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Status(Guid productId, [FromBody] StatusRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        var result = request.IsActive
            ? await sender.Send(new ActivateProduct(productId, ExpectedVersion), cancellationToken)
            : await sender.Send(new DeactivateProduct(productId, ExpectedVersion), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: request.IsActive ? "catalog.product_published" : "catalog.product_unpublished",
                EntityType: "Product",
                EntityId: productId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["isActive"] = request.IsActive }), cancellationToken);
        }
        return Mutation(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpDelete("{productId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Delete(Guid productId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SoftDeleteProduct(productId, ExpectedVersion), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "catalog.product_soft_deleted",
                EntityType: "Product",
                EntityId: productId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId), cancellationToken);
        }
        return Mutation(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost("{productId:guid}/reviews")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> AddReview(Guid productId, [FromBody] AddReviewRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new AddProductReview(productId, ExpectedVersion, request.UserId,
            request.Rating, request.Comment), cancellationToken));

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpDelete("{productId:guid}/reviews/{reviewId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> RemoveReview(Guid productId, Guid reviewId,
        [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RemoveProductReview(productId, ExpectedVersion, reviewId), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "catalog.review_removed",
                EntityType: "ProductReview",
                EntityId: reviewId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["productId"] = productId.ToString("D") }), cancellationToken);
        }
        return Mutation(result);
    }
}
