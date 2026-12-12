using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Queries;

internal static class OrderMapper
{
    internal static OrderAddressDto ToDto(Address address) => new(
        address.RecipientName,
        address.Line1,
        address.Line2,
        address.City,
        address.StateOrProvince,
        address.PostalCode,
        address.Country,
        address.Phone);

    internal static OrderItemDto ToDto(OrderItem item) => new(
        item.Id.Value,
        item.Product.ProductId,
        item.Product.ProductVariantId,
        item.Product.ProductName,
        item.Product.ProductSku,
        item.Product.VariantSku,
        item.Product.EffectiveSku,
        item.Product.Size,
        item.Product.Color,
        item.Product.ImageUrl,
        item.UnitPrice.Amount,
        item.Quantity,
        item.LineTotal.Amount,
        item.Currency.Code);

    internal static OrderDetailsDto ToDetailsDto(Order order) => new(
        order.Id.Value,
        order.OrderNumber.Value,
        order.CustomerId.Value,
        order.Status,
        order.PaymentStatus,
        ToDto(order.ShippingAddress),
        order.BillingAddress is null ? null : ToDto(order.BillingAddress),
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
        order.Items.Select(ToDto).ToArray(),
        order.PaymentMethod);
}
