using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Common.Contracts;

namespace NorthStar.Api.Catalog.Controllers;

[Route("api/catalog/admin/products/{productId:guid}/variants")]
[Authorize(Policy = AuthPolicies.CatalogManage)]
public sealed class ProductVariantsController(ISender sender, IAuthoritativeStockReader? stockReader = null) : CatalogController
{
    private readonly IAuthoritativeStockReader _stockReader = stockReader ?? DisabledAuthoritativeStockReader.Instance;

    [HttpPost]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Add(Guid productId, [FromBody] AddVariantRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new AddVariant(productId, ExpectedVersion, request.Size, request.Color, request.VariantSKU, request.StockQuantity, request.PriceOverride), cancellationToken));

    [HttpPut("{variantId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Update(Guid productId, Guid variantId, [FromBody] UpdateVariantRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new UpdateVariant(productId, ExpectedVersion, variantId, request.Size, request.Color, request.VariantSKU, request.PriceOverride), cancellationToken));

    [HttpDelete("{variantId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Remove(Guid productId, Guid variantId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new RemoveVariant(productId, ExpectedVersion, variantId), cancellationToken));

    [HttpPut("{variantId:guid}/status")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Status(Guid productId, Guid variantId, [FromBody] StatusRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new SetVariantActive(productId, ExpectedVersion, variantId, request.IsActive), cancellationToken));

    [HttpPost("{variantId:guid}/stock/restock")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Restock(Guid productId, Guid variantId, [FromBody] StockRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        if (_stockReader.IsAuthoritativeEnabled)
            return ApiHttpErrors.Response(HttpContext, 409, [new ApiError("catalog.inventory_managed_stock", "Stock quantities are managed through warehouse Inventory endpoints (/api/inventory/receive, /increase, /adjust).")]);

        return Mutation(await sender.Send(new RestockVariant(productId, ExpectedVersion, variantId, request.Quantity), cancellationToken));
    }

    [HttpPost("{variantId:guid}/stock/reduce")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> ReduceStock(Guid productId, Guid variantId, [FromBody] StockRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken)
    {
        if (_stockReader.IsAuthoritativeEnabled)
            return ApiHttpErrors.Response(HttpContext, 409, [new ApiError("catalog.inventory_managed_stock", "Stock quantities are managed through warehouse Inventory endpoints (/api/inventory/decrease, /adjust).")]);

        return Mutation(await sender.Send(new ReduceVariantStock(productId, ExpectedVersion, variantId, request.Quantity), cancellationToken));
    }

    [HttpPut("{variantId:guid}/images/{imageId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> AssignImage(Guid productId, Guid variantId, Guid imageId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new AssignVariantImage(productId, ExpectedVersion, variantId, imageId), cancellationToken));

    [HttpDelete("{variantId:guid}/images/{imageId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> RemoveImage(Guid productId, Guid variantId, Guid imageId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new RemoveVariantImage(productId, ExpectedVersion, variantId, imageId), cancellationToken));
}
