namespace NorthStar.Application.Wishlist.Queries;

public sealed record WishlistDto(Guid? Id, IReadOnlyList<WishlistItemDto> Items, int Page, int PageSize, int TotalCount);

public sealed record WishlistItemDto(Guid ProductId, DateTime AddedAt, string? ProductName, string? ProductImageUrl,
    bool IsAvailable);

public sealed record WishlistItemExistsDto(bool Exists);
