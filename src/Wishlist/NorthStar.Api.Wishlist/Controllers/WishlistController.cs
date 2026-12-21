using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Wishlist.Contracts;
using NorthStar.Application.Common;
using NorthStar.Application.Wishlist.Commands;
using NorthStar.Application.Wishlist.Queries;

namespace NorthStar.Api.Wishlist.Controllers;

[ApiController]
[Authorize]
[Route("api/wishlist")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public sealed class WishlistController(ISender sender) : ControllerBase
{
    private string CustomerId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;

    [HttpGet]
    [ProducesResponseType<WishlistDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, [FromQuery] bool descending = true) =>
        Respond(await sender.Send(new GetWishlist(CustomerId, page, pageSize, descending), cancellationToken));

    [HttpGet("items/{productId:guid}/exists")]
    [ProducesResponseType<WishlistItemExistsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Exists(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new CheckWishlistItem(CustomerId, productId), cancellationToken));

    [HttpPost("items")]
    [ProducesResponseType<WishlistMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(AddWishlistItemRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new AddWishlistItem(CustomerId, request.ProductId), cancellationToken));

    [HttpDelete("items/{productId:guid}")]
    [ProducesResponseType<WishlistMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Remove(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new RemoveWishlistItem(CustomerId, productId), cancellationToken));

    [HttpDelete("items")]
    [ProducesResponseType<WishlistMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Clear(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ClearWishlist(CustomerId), cancellationToken));

    private IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
