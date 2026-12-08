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

[Route("api/catalog/admin/products/{productId:guid}/images")]
[Authorize(Policy = AuthPolicies.CatalogManage)]
public sealed class ProductImagesController(ISender sender) : CatalogController
{
    [HttpPost]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Add(Guid productId, [FromBody] AddImageRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new AddProductImage(productId, ExpectedVersion, request.ImageUrl, request.SortOrder, request.MakePrimary), cancellationToken));

    [HttpPut("{imageId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Update(Guid productId, Guid imageId, [FromBody] UpdateImageRequest request, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new UpdateProductImage(productId, ExpectedVersion, imageId, request.ImageUrl, request.SortOrder), cancellationToken));

    [HttpDelete("{imageId:guid}")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> Remove(Guid productId, Guid imageId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new RemoveProductImage(productId, ExpectedVersion, imageId), cancellationToken));

    [HttpPut("{imageId:guid}/primary")]
    [ProductVersion]
    [ProducesResponseType<ProductMutationResult>(200)]
    public async Task<IActionResult> SetPrimary(Guid productId, Guid imageId, [FromHeader(Name = "If-Match"), Required] string ifMatch, CancellationToken cancellationToken) =>
        Mutation(await sender.Send(new SetPrimaryProductImage(productId, ExpectedVersion, imageId), cancellationToken));
}

