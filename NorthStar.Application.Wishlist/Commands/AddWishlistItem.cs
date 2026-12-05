using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Wishlist.Abstractions;
using NorthStar.Domain.Wishlist;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Application.Wishlist.Commands;

public sealed record AddWishlistItem(string CustomerId, Guid ProductId) : WishlistRequest<WishlistMutationResult>(CustomerId);

public sealed class AddWishlistItemValidator : WishlistRequestValidator<AddWishlistItem, WishlistMutationResult>
{
    public AddWishlistItemValidator() => RuleFor(request => request.ProductId).NotEmpty();
}

public sealed class AddWishlistItemHandler(IWishlistRepository repository, IWishlistUnitOfWork unitOfWork,
    ICartProductCatalog catalog, WishlistOptions options, ILogger<AddWishlistItemHandler>? logger = null)
    : IRequestHandler<AddWishlistItem, Result<WishlistMutationResult>>
{
    private readonly ILogger<AddWishlistItemHandler> _logger = logger ?? NullLogger<AddWishlistItemHandler>.Instance;

    public async Task<Result<WishlistMutationResult>> Handle(AddWishlistItem request, CancellationToken cancellationToken)
    {
        var wishlist = await repository.GetForUpdateAsync(request.CustomerId, cancellationToken);
        if (wishlist?.ContainsProduct(request.ProductId) == true)
            return Result<WishlistMutationResult>.Failure(WishlistErrors.AlreadySaved);

        var products = await catalog.GetProductsAsync([request.ProductId], cancellationToken);
        if (!products.ContainsKey(request.ProductId))
            return Result<WishlistMutationResult>.Failure(WishlistErrors.ProductNotFound);

        var target = wishlist ?? SavedWishlist.Create(request.CustomerId);
        var status = target.AddProduct(request.ProductId, options.MaxItems);
        if (status == AddProductStatus.CapacityReached)
        {
            _logger.LogWarning("Wishlist capacity limit reached. CustomerId={CustomerId}, MaxItems={MaxItems}",
                request.CustomerId, options.MaxItems);
            return Result<WishlistMutationResult>.Failure(WishlistErrors.CapacityReached(options.MaxItems));
        }
        if (status == AddProductStatus.AlreadySaved)
            return Result<WishlistMutationResult>.Failure(WishlistErrors.AlreadySaved);

        if (wishlist is null)
            repository.Add(target);
        if (await unitOfWork.TrySaveChangesAsync(cancellationToken))
        {
            _logger.LogInformation("Wishlist item added. CustomerId={CustomerId}, WishlistId={WishlistId}, ProductId={ProductId}",
                request.CustomerId, target.Id.Value, request.ProductId);
            return Result<WishlistMutationResult>.Success(new(target.Id.Value, request.ProductId));
        }

        var alreadySaved = await repository.ContainsAsync(request.CustomerId, request.ProductId, cancellationToken);
        var error = alreadySaved ? WishlistErrors.AlreadySaved : WishlistErrors.Concurrency;
        _logger.LogWarning("Add wishlist item failed on save. CustomerId={CustomerId}, ProductId={ProductId}, ErrorCodes={ErrorCodes}",
            request.CustomerId, request.ProductId, error.Code);
        return Result<WishlistMutationResult>.Failure(error);
    }
}
