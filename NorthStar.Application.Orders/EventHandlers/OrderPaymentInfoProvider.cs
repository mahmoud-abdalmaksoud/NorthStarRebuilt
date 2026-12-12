using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Orders.Enums;
using PaymentsMethod = NorthStar.Domain.Payments.Enums.PaymentMethod;

namespace NorthStar.Application.Orders.EventHandlers;

/// <summary>
/// Implements Payments' read-only IOrderPaymentInfoProvider using Orders' read repository
/// so Payments can validate orders and trusted server-side totals without a circular module reference.
/// </summary>
internal sealed class OrderPaymentInfoProvider(IOrderReadRepository orderReadRepository) : IOrderPaymentInfoProvider
{
    public async Task<OrderPaymentSnapshot?> GetOrderForPaymentAsync(
        Guid orderId, string actorUserId, bool isAdmin, CancellationToken cancellationToken)
    {
        var order = await orderReadRepository.GetByIdAsync(orderId, cancellationToken);
        if (order is null)
            return null;

        if (!isAdmin && !string.Equals(order.CustomerId, actorUserId, StringComparison.Ordinal))
            return null;

        return new OrderPaymentSnapshot(
            order.Id,
            order.OrderNumber,
            order.CustomerId,
            IsPayable: order.Status == OrderStatus.PendingPayment && order.PaymentMethod == PaymentMethod.Stripe,
            order.Subtotal,
            order.DiscountAmount,
            order.ShippingCost,
            order.TaxAmount,
            order.TotalAmount,
            order.Currency,
            order.CouponCode,
            order.ShippingMethodName,
            order.ReservationExpiresAt,
            order.Items.Select(item => new OrderPaymentLineItem(
                item.ProductName,
                BuildDescription(item),
                item.UnitPrice,
                item.Quantity)).ToArray(),
            PaymentMethod: order.PaymentMethod == PaymentMethod.CashOnDelivery
                ? PaymentsMethod.CashOnDelivery
                : PaymentsMethod.Stripe);
    }

    private static string? BuildDescription(OrderItemDto item)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(item.Size)) parts.Add($"Size {item.Size}");
        if (!string.IsNullOrWhiteSpace(item.Color)) parts.Add(item.Color);
        if (!string.IsNullOrWhiteSpace(item.EffectiveSku)) parts.Add($"SKU {item.EffectiveSku}");
        return parts.Count > 0 ? string.Join(" / ", parts) : null;
    }
}
