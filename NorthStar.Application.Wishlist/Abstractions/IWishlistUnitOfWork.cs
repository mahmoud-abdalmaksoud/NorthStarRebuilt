namespace NorthStar.Application.Wishlist.Abstractions;

public interface IWishlistUnitOfWork
{
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}
