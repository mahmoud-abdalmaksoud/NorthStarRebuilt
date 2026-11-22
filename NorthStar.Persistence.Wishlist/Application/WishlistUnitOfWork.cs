using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Wishlist.Abstractions;

namespace NorthStar.Persistence.Wishlist.Application;

internal sealed class WishlistUnitOfWork(WishlistDbContext context) : IWishlistUnitOfWork
{
    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        // EF commits the wishlist version and item changes in one transaction.
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (IsWriteConflict(exception))
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }

    private static bool IsWriteConflict(Exception exception) => exception is
        DbUpdateConcurrencyException or
        DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 or 1205 } } or
        InvalidOperationException { InnerException: DbUpdateException { InnerException: SqlException { Number: 1205 } } };
}
