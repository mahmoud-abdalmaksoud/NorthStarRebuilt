using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Commands;

public sealed record ClearWishlist(string CustomerId) : WishlistRequest<WishlistMutationResult>(CustomerId);

public sealed class ClearWishlistValidator : WishlistRequestValidator<ClearWishlist, WishlistMutationResult>;

public sealed class ClearWishlistHandler(
    IWishlistRepository repository,
    IWishlistUnitOfWork unitOfWork,
    ILogger<ClearWishlistHandler>? logger = null)
    : IRequestHandler<ClearWishlist, Result<WishlistMutationResult>>
{
    private readonly ILogger<ClearWishlistHandler> _logger = logger ?? NullLogger<ClearWishlistHandler>.Instance;

    public async Task<Result<WishlistMutationResult>> Handle(ClearWishlist request, CancellationToken cancellationToken)
    {
        var wishlist = await repository.GetForUpdateAsync(request.CustomerId, cancellationToken);
        if (wishlist?.Clear() == true)
        {
            if (!await unitOfWork.TrySaveChangesAsync(cancellationToken))
            {
                _logger.LogWarning("Clear wishlist failed due to concurrency conflict. CustomerId={CustomerId}, WishlistId={WishlistId}",
                    request.CustomerId, wishlist.Id.Value);
                return Result<WishlistMutationResult>.Failure(WishlistErrors.Concurrency);
            }

            _logger.LogInformation("Wishlist cleared. CustomerId={CustomerId}, WishlistId={WishlistId}",
                request.CustomerId, wishlist.Id.Value);
        }

        return Result<WishlistMutationResult>.Success(new(wishlist?.Id.Value, null));
    }
}
