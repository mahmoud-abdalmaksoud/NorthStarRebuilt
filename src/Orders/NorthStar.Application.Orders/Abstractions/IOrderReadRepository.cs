using NorthStar.Application.Orders.Queries;

namespace NorthStar.Application.Orders.Abstractions;

public interface IOrderReadRepository
{
    Task<OrderDetailsDto?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken);
    Task<OrdersPagedResult<OrderSummaryDto>> ListCustomerOrdersAsync(CustomerOrderSearch search, CancellationToken cancellationToken);
    Task<OrdersPagedResult<OrderSummaryDto>> ListAdminOrdersAsync(AdminOrderSearch search, CancellationToken cancellationToken);
}
