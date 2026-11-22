using FluentValidation;
using MediatR;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Queries;

public sealed record CheckWishlistItem(string CustomerId, Guid ProductId)
    : WishlistRequest<WishlistItemExistsDto>(CustomerId);

public sealed class CheckWishlistItemValidator : WishlistRequestValidator<CheckWishlistItem, WishlistItemExistsDto>
{
    public CheckWishlistItemValidator() => RuleFor(request => request.ProductId).NotEmpty();
}

public sealed class CheckWishlistItemHandler(IWishlistRepository repository)
    : IRequestHandler<CheckWishlistItem, Result<WishlistItemExistsDto>>
{
    public async Task<Result<WishlistItemExistsDto>> Handle(CheckWishlistItem request, CancellationToken cancellationToken) =>
        Result<WishlistItemExistsDto>.Success(new(
            await repository.ContainsAsync(request.CustomerId, request.ProductId, cancellationToken)));
}
