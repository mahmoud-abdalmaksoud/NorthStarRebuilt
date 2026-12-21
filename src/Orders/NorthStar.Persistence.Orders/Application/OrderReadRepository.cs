using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class OrderReadRepository(OrdersDbContext context) : IOrderReadRepository
{
    public async Task<OrderDetailsDto?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var typedId = OrderId.From(orderId);
        var order = await context.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);

        return order is null ? null : MapDetails(order);
    }

    public async Task<OrdersPagedResult<OrderSummaryDto>> ListCustomerOrdersAsync(
        CustomerOrderSearch search, CancellationToken cancellationToken)
    {
        var customerId = CustomerId.From(search.CustomerId);
        var query = context.Orders.AsNoTracking().Where(o => o.CustomerId == customerId);

        if (search.Status.HasValue)
            query = query.Where(o => o.Status == search.Status.Value);

        return await ExecutePagedSummaryAsync(query, search.Page, search.PageSize, cancellationToken);
    }

    public async Task<OrdersPagedResult<OrderSummaryDto>> ListAdminOrdersAsync(
        AdminOrderSearch search, CancellationToken cancellationToken)
    {
        var query = context.Orders.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search.CustomerId))
        {
            var customerId = CustomerId.From(search.CustomerId.Trim());
            query = query.Where(o => o.CustomerId == customerId);
        }

        if (search.Status.HasValue)
            query = query.Where(o => o.Status == search.Status.Value);

        if (!string.IsNullOrWhiteSpace(search.OrderNumber))
        {
            var orderNumber = OrderNumber.From(search.OrderNumber);
            query = query.Where(o => o.OrderNumber == orderNumber);
        }

        if (search.FromUtc.HasValue)
            query = query.Where(o => o.CreatedAt >= DateTime.SpecifyKind(search.FromUtc.Value, DateTimeKind.Utc));

        if (search.ToUtc.HasValue)
            query = query.Where(o => o.CreatedAt <= DateTime.SpecifyKind(search.ToUtc.Value, DateTimeKind.Utc));

        return await ExecutePagedSummaryAsync(query, search.Page, search.PageSize, cancellationToken);
    }

    private static async Task<OrdersPagedResult<OrderSummaryDto>> ExecutePagedSummaryAsync(
        IQueryable<Order> query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var totalCount = await query.CountAsync(cancellationToken);
        if (totalCount == 0)
            return new OrdersPagedResult<OrderSummaryDto>([], page, pageSize, 0);

        var rows = await query
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                CustomerId = o.CustomerId,
                o.Status,
                o.PaymentMethod,
                o.PaymentStatus,
                ItemCount = o.Items.Sum(i => i.Quantity),
                Subtotal = EF.Property<decimal>(o, Order.SubtotalFieldName),
                DiscountAmount = EF.Property<decimal>(o, Order.DiscountFieldName),
                ShippingCost = EF.Property<decimal>(o, Order.ShippingCostFieldName),
                TaxAmount = EF.Property<decimal>(o, Order.TaxFieldName),
                TotalAmount = EF.Property<decimal>(o, Order.TotalFieldName),
                Currency = o.Currency,
                o.CreatedAt,
                o.PaidAt,
                o.ShippedAt,
                o.DeliveredAt,
                o.CancelledAt,
                o.RefundedAt
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new OrderSummaryDto(
            r.Id.Value,
            r.OrderNumber.Value,
            r.CustomerId.Value,
            r.Status,
            r.PaymentStatus,
            r.ItemCount,
            r.Subtotal,
            r.DiscountAmount,
            r.ShippingCost,
            r.TaxAmount,
            r.TotalAmount,
            r.Currency.Code,
            r.CreatedAt,
            r.PaidAt,
            r.ShippedAt,
            r.DeliveredAt,
            r.CancelledAt,
            r.RefundedAt,
            r.PaymentMethod)).ToArray();

        return new OrdersPagedResult<OrderSummaryDto>(items, page, pageSize, totalCount);
    }

    private static OrderDetailsDto MapDetails(Order order) => new(
        order.Id.Value,
        order.OrderNumber.Value,
        order.CustomerId.Value,
        order.Status,
        order.PaymentStatus,
        MapAddress(order.ShippingAddress),
        order.BillingAddress is null ? null : MapAddress(order.BillingAddress),
        order.ShippingMethodCode,
        order.ShippingMethodName,
        order.CouponCode,
        order.Subtotal.Amount,
        order.DiscountAmount.Amount,
        order.ShippingCost.Amount,
        order.TaxAmount.Amount,
        order.TotalAmount.Amount,
        order.Currency.Code,
        order.ReservationId,
        order.ReservationExpiresAt,
        order.PaymentProvider,
        order.PaymentIntentId,
        order.PaymentFailureReason,
        order.CancellationReason,
        order.RefundReason,
        order.ShippingCarrier,
        order.ShippingTrackingNumber,
        order.CreatedAt,
        order.UpdatedAt,
        order.PaidAt,
        order.ProcessingStartedAt,
        order.ShippedAt,
        order.DeliveredAt,
        order.CancelledAt,
        order.RefundedAt,
        order.Items
            .OrderBy(i => i.ProductName)
            .ThenBy(i => i.Id.Value)
            .Select(i => new OrderItemDto(
                i.Id.Value,
                i.ProductId,
                i.ProductVariantId,
                i.ProductName,
                i.ProductSku,
                i.VariantSku,
                i.VariantSku ?? i.ProductSku,
                i.Size,
                i.Color,
                i.ImageUrl,
                i.UnitPrice.Amount,
                i.Quantity,
                i.LineTotal.Amount,
                i.Currency.Code))
            .ToArray(),
        order.PaymentMethod);

    private static OrderAddressDto MapAddress(Address address) => new(
        address.RecipientName,
        address.Line1,
        address.Line2,
        address.City,
        address.StateOrProvince,
        address.PostalCode,
        address.Country,
        address.Phone);
}
