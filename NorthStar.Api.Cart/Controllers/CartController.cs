using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Cart.Contracts;
using NorthStar.Api.Common;
using NorthStar.Application.Cart.Commands;
using NorthStar.Application.Cart.Queries;
using NorthStar.Application.Common;

namespace NorthStar.Api.Cart.Controllers;

[ApiController]
[Authorize]
[Route("api/cart")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public sealed class CartController(ISender sender) : ControllerBase
{
    private string CurrentUserId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;

    [HttpGet]
    [ProducesResponseType<CartDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetCart(CurrentUserId), cancellationToken));

    [HttpPost("items")]
    [ProducesResponseType<CartMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(AddCartItemRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new AddCartItem(CurrentUserId, request.ProductId, request.Quantity, request.VariantId),
            cancellationToken));

    [HttpPut("items/{itemId:guid}")]
    [ProducesResponseType<CartMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid itemId, UpdateCartItemRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new UpdateCartItem(CurrentUserId, itemId, request.Quantity), cancellationToken));

    [HttpDelete("items/{itemId:guid}")]
    [ProducesResponseType<CartMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Remove(Guid itemId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new RemoveCartItem(CurrentUserId, itemId), cancellationToken));

    [HttpDelete("items")]
    [ProducesResponseType<CartMutationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Clear(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ClearCart(CurrentUserId), cancellationToken));

    private IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
