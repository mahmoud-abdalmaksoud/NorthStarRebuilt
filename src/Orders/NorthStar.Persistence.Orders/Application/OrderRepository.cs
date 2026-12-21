using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class OrderRepository(OrdersDbContext context) : IOrderRepository
{
    public Task<Order?> GetForUpdateAsync(OrderId id, CancellationToken cancellationToken) =>
        context.Orders
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public Task<Order?> GetByPaymentIntentForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken) =>
        context.Orders
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.PaymentIntentId == paymentIntentId, cancellationToken);

    public Task<Order?> GetByReservationForUpdateAsync(Guid reservationId, CancellationToken cancellationToken) =>
        context.Orders
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.ReservationId == reservationId, cancellationToken);

    public void Add(Order order) => context.Orders.Add(order);
}
