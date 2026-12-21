using NorthStar.Domain.Inventory;

namespace NorthStar.Application.Inventory.Abstractions;

public interface IStockMovementRepository
{
    void Add(StockMovement movement);
    void AddRange(IEnumerable<StockMovement> movements);
}
