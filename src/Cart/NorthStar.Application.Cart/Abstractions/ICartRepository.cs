using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Application.Cart.Abstractions;

public interface ICartRepository
{
    Task<ShoppingCart?> GetAsync(string userId, CancellationToken cancellationToken);
    Task<ShoppingCart?> GetForUpdateAsync(string userId, CancellationToken cancellationToken);
    void Add(ShoppingCart cart);
}
