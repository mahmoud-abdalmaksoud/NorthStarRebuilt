namespace NorthStar.Domain.Orders.Common;

public interface IOrderDomainEvent
{
    DateTime OccurredAt { get; }
}
