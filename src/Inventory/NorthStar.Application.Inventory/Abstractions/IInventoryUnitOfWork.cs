namespace NorthStar.Application.Inventory.Abstractions;

public enum InventoryUniqueConstraintKind
{
    Unknown = 0,
    WarehouseCode = 1,
    InventoryItemKey = 2,
    OrderReservation = 3
}

public sealed class InventoryConcurrencyConflictException(string message, Exception innerException)
    : Exception(message, innerException);

public sealed class InventoryUniqueConstraintException(InventoryUniqueConstraintKind kind, string message, Exception innerException)
    : Exception(message, innerException)
{
    public InventoryUniqueConstraintKind Kind { get; } = kind;
}

public interface IInventoryUnitOfWork
{
    Task BeginAsync(CancellationToken cancellationToken);
    Task CommitAsync(CancellationToken cancellationToken);
    Task RollbackAsync(CancellationToken cancellationToken);
}
