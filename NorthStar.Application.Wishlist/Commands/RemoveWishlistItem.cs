using FluentValidation;
using MediatR;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Commands;

public sealed record RemoveWishlistItem(string CustomerId, Guid ProductId)
    : WishlistRequest<WishlistMutationResult>(CustomerId);

public sealed class RemoveWishlistItemValidator : WishlistRequestValidator<RemoveWishlistItem, WishlistMutationResult>
{
    public RemoveWishlistItemValidator() => RuleFor(request => request.ProductId).NotEmpty();
}

public sealed class RemoveWishlistItemHandler(IWishlistRepository repository, IWishlistUnitOfWork unitOfWork)
    : IRequestHandler<RemoveWishlistItem, Result<WishlistMutationResult>>
{
    public async Task<Result<WishlistMutationResult>> Handle(RemoveWishlistItem request, CancellationToken cancellationToken)
    {
        var wishlist = await repository.GetForUpdateAsync(request.CustomerId, cancellationToken);
        if (wishlist is null || !wishlist.RemoveProduct(request.ProductId))
            return Result<WishlistMutationResult>.Failure(WishlistErrors.ItemNotFound);

        return await unitOfWork.TrySaveChangesAsync(cancellationToken)
            ? Result<WishlistMutationResult>.Success(new(wishlist.Id.Value, request.ProductId))
            : Result<WishlistMutationResult>.Failure(WishlistErrors.Concurrency);
    }
}
