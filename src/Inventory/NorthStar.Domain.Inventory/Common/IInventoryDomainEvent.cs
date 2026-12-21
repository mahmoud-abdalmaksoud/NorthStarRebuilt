namespace NorthStar.Domain.Inventory.Common;

public interface IInventoryDomainEvent
{
    DateTime OccurredAt { get; }
}
