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

[Route("api/catalog/admin/products/deleted")]
[Authorize(Policy = AuthPolicies.CatalogRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeletedProductsController(ISender sender, IAuditWriter auditWriter) : CatalogController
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

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost("{productId:guid}/restore")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Restore(Guid productId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RestoreProduct(productId, ExpectedVersion), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "catalog.product_restored",
                EntityType: "Product",
                EntityId: productId.ToString("D"),
                Result: "Succeeded",
                ActorId: User.FindFirstValue(AuthPolicies.SubjectClaim) ?? "unknown",
                ActorDisplayName: User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
                StaffSessionId: User.FindFirstValue(AuthPolicies.SessionIdClaim)), cancellationToken);
        }
        return Mutation(result);
    }
}
