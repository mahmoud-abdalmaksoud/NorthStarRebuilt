using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Application.Wishlist.Queries;

public sealed record GetWishlist(string CustomerId, int Page = 1, int PageSize = 20, bool Descending = true)
    : WishlistRequest<WishlistDto>(CustomerId);

public sealed class GetWishlistValidator : WishlistRequestValidator<GetWishlist, WishlistDto>
{
    public GetWishlistValidator()
    {
        const int maxPageSize = 100;
        RuleFor(request => request.Page).InclusiveBetween(1, int.MaxValue / maxPageSize);
        RuleFor(request => request.PageSize).InclusiveBetween(1, maxPageSize);
    }
}

public sealed class GetWishlistHandler(
    IWishlistRepository repository,
    ICartProductCatalog catalog,
    IInventoryAvailabilityService inventory)
    : IRequestHandler<GetWishlist, Result<WishlistDto>>
{
    public async Task<Result<WishlistDto>> Handle(GetWishlist request, CancellationToken cancellationToken)
    {
        var page = await repository.GetPageAsync(request.CustomerId, request.Page, request.PageSize,
            request.Descending, cancellationToken);
        if (page.Items.Count == 0)
            return Result<WishlistDto>.Success(new(page.Id, [], request.Page, request.PageSize, page.TotalCount));

        var productIds = page.Items.Select(item => item.ProductId).ToArray();
        var products = await catalog.GetProductsAsync(productIds, cancellationToken);
        var availability = await inventory.GetAvailabilityAsync(productIds, cancellationToken);

        var items = page.Items.Select(item =>
        {
            var product = products.GetValueOrDefault(item.ProductId);
            var isAvailable = product is { IsActive: true } && product.Offers.Any(offer =>
                offer.IsActive &&
                availability.TryGetValue(new ProductStockKey(product.Id, offer.VariantId), out var stock) &&
                stock.FulfillableAvailable >= 1);
            return new WishlistItemDto(item.ProductId, item.AddedAt, product?.Name, product?.ImageUrl, isAvailable);
        }).ToArray();

        return Result<WishlistDto>.Success(new(page.Id, items, request.Page, request.PageSize, page.TotalCount));
    }
}
