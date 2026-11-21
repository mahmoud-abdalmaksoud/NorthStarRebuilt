using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Cart.Abstractions;

namespace NorthStar.Persistence.Cart.Application;

internal sealed class CartUnitOfWork(CartDbContext context) : ICartUnitOfWork
{
    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        // EF saves the cart rowversion update and item changes in one transaction.
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return false;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Concurrent first additions can race on the unique user index.
            context.ChangeTracker.Clear();
            return false;
        }
    }
}
