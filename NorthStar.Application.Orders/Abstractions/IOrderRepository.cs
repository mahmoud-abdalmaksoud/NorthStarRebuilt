using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Abstractions;

public interface IOrderRepository
{
    Task<Order?> GetForUpdateAsync(OrderId id, CancellationToken cancellationToken);
    Task<Order?> GetByPaymentIntentForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken);
    Task<Order?> GetByReservationForUpdateAsync(Guid reservationId, CancellationToken cancellationToken);
    void Add(Order order);
}
