using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Cart.Abstractions;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Persistence.Cart.Application;

internal sealed class CartRepository(CartDbContext context) : ICartRepository
{
    public Task<ShoppingCart?> GetAsync(string userId, CancellationToken cancellationToken) =>
        context.Carts.AsNoTracking().Include(cart => cart.Items)
            .SingleOrDefaultAsync(cart => cart.UserId == userId, cancellationToken);

    public Task<ShoppingCart?> GetForUpdateAsync(string userId, CancellationToken cancellationToken) =>
        context.Carts.Include(cart => cart.Items).SingleOrDefaultAsync(cart => cart.UserId == userId, cancellationToken);

    public void Add(ShoppingCart cart) => context.Carts.Add(cart);
}
