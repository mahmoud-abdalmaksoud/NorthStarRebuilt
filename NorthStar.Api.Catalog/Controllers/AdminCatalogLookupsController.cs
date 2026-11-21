using MediatR;
using Microsoft.AspNetCore.Authorization;
using NorthStar.Api.Common;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Controllers;

public sealed record CreateCatalogLookupRequest(string Name);

[Route("api/catalog/admin")]
[Authorize(Policy = AuthPolicies.Admin)]
public sealed class AdminCatalogLookupsController(ISender sender) : CatalogController
{
    [HttpPost("brands")]
    [ProducesResponseType<BrandLookupDto>(201)]
    public async Task<IActionResult> CreateBrand([FromBody] CreateCatalogLookupRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateBrand(request.Name), cancellationToken);
        return result.IsSuccess ? Created("/api/catalog/brands", result.Value) : Respond(result);
    }

    [HttpPost("categories")]
    [ProducesResponseType<CategoryLookupDto>(201)]
    public async Task<IActionResult> CreateCategory([FromBody] CreateCatalogLookupRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateCategory(request.Name), cancellationToken);
        return result.IsSuccess ? Created("/api/catalog/categories", result.Value) : Respond(result);
    }
}
