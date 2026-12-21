using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Contracts;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Controllers;

[AllowAnonymous]
[Route("api/catalog")]
public sealed class CatalogLookupsController(ISender sender) : CatalogController
{
    [HttpGet("brands")]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 300)]
    [ProducesResponseType<IReadOnlyList<BrandLookupDto>>(200)]
    public async Task<IActionResult> Brands(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ListBrands(), cancellationToken));

    [HttpGet("categories")]
    [ResponseCache(
        Location = ResponseCacheLocation.Any,
        Duration = 300)]
    [ProducesResponseType<IReadOnlyList<CategoryLookupDto>>(200)]
    public async Task<IActionResult> Categories(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ListCategories(), cancellationToken));
}

