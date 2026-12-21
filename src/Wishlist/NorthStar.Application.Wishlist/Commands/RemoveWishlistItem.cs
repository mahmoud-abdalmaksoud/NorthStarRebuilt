using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Commands;

public sealed record RemoveWishlistItem(string CustomerId, Guid ProductId)
    : WishlistRequest<WishlistMutationResult>(CustomerId);

public sealed class RemoveWishlistItemValidator : WishlistRequestValidator<RemoveWishlistItem, WishlistMutationResult>
{
    public RemoveWishlistItemValidator() => RuleFor(request => request.ProductId).NotEmpty();
}

public sealed class RemoveWishlistItemHandler(
    IWishlistRepository repository,
    IWishlistUnitOfWork unitOfWork,
    ILogger<RemoveWishlistItemHandler>? logger = null)
    : IRequestHandler<RemoveWishlistItem, Result<WishlistMutationResult>>
{
    private readonly ILogger<RemoveWishlistItemHandler> _logger = logger ?? NullLogger<RemoveWishlistItemHandler>.Instance;

    public async Task<Result<WishlistMutationResult>> Handle(RemoveWishlistItem request, CancellationToken cancellationToken)
    {
        var wishlist = await repository.GetForUpdateAsync(request.CustomerId, cancellationToken);
        if (wishlist is null || !wishlist.RemoveProduct(request.ProductId))
        {
            _logger.LogWarning("Remove wishlist item failed because item was not found. CustomerId={CustomerId}, ProductId={ProductId}",
                request.CustomerId, request.ProductId);
            return Result<WishlistMutationResult>.Failure(WishlistErrors.ItemNotFound);
        }

        if (await unitOfWork.TrySaveChangesAsync(cancellationToken))
        {
            _logger.LogInformation("Wishlist item removed. CustomerId={CustomerId}, WishlistId={WishlistId}, ProductId={ProductId}",
                request.CustomerId, wishlist.Id.Value, request.ProductId);
            return Result<WishlistMutationResult>.Success(new(wishlist.Id.Value, request.ProductId));
        }

        _logger.LogWarning("Remove wishlist item failed due to concurrency conflict. CustomerId={CustomerId}, WishlistId={WishlistId}, ProductId={ProductId}",
            request.CustomerId, wishlist.Id.Value, request.ProductId);
        return Result<WishlistMutationResult>.Failure(WishlistErrors.Concurrency);
    }
}
