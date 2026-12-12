using NorthStar.Domain.Payments.Enums;

namespace NorthStar.Application.Payments.Abstractions;

public sealed record OrderPaymentLineItem(
    string Name,
    string? Description,
    decimal UnitPrice,
    int Quantity);

public sealed record OrderPaymentSnapshot(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    bool IsPayable,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    string? CouponCode,
    string? ShippingMethodName,
    DateTime? ReservationExpiresAtUtc,
    IReadOnlyList<OrderPaymentLineItem> Items,
    string? CustomerEmail = null,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

/// <summary>
/// Read-only lookup implemented by Orders so Payments can validate orders and trusted server-side
/// totals without introducing a circular reference from Payments to Orders.
/// </summary>
public interface IOrderPaymentInfoProvider
{
    Task<OrderPaymentSnapshot?> GetOrderForPaymentAsync(
        Guid orderId, string actorUserId, bool isAdmin, CancellationToken cancellationToken);
}
