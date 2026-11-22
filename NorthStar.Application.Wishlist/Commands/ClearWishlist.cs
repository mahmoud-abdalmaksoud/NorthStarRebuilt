using MediatR;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Commands;

public sealed record ClearWishlist(string CustomerId) : WishlistRequest<WishlistMutationResult>(CustomerId);

public sealed class ClearWishlistValidator : WishlistRequestValidator<ClearWishlist, WishlistMutationResult>;

public sealed class ClearWishlistHandler(IWishlistRepository repository, IWishlistUnitOfWork unitOfWork)
    : IRequestHandler<ClearWishlist, Result<WishlistMutationResult>>
{
    public async Task<Result<WishlistMutationResult>> Handle(ClearWishlist request, CancellationToken cancellationToken)
    {
        var wishlist = await repository.GetForUpdateAsync(request.CustomerId, cancellationToken);
        if (wishlist?.Clear() == true && !await unitOfWork.TrySaveChangesAsync(cancellationToken))
            return Result<WishlistMutationResult>.Failure(WishlistErrors.Concurrency);

        return Result<WishlistMutationResult>.Success(new(wishlist?.Id.Value, null));
    }
}
