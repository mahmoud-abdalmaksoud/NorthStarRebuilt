namespace NorthStar.Application.Cart.Abstractions;

public interface ICartUnitOfWork
{
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}
