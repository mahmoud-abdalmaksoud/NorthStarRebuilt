using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Application.Orders.Queries;

public sealed record OrdersPagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record OrderAddressDto(
    string RecipientName,
    string Line1,
    string? Line2,
    string City,
    string? StateOrProvince,
    string PostalCode,
    string Country,
    string? Phone);

public sealed record OrderItemDto(
    Guid Id,
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string ProductSku,
    string? VariantSku,
    string EffectiveSku,
    string? Size,
    string? Color,
    string? ImageUrl,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal,
    string Currency);

public sealed record OrderSummaryDto(
    Guid Id,
    string OrderNumber,
    string CustomerId,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    int ItemCount,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    DateTime? RefundedAt,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record OrderDetailsDto(
    Guid Id,
    string OrderNumber,
    string CustomerId,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    OrderAddressDto ShippingAddress,
    OrderAddressDto? BillingAddress,
    string ShippingMethodCode,
    string ShippingMethodName,
    string? CouponCode,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    Guid? ReservationId,
    DateTime? ReservationExpiresAt,
    string? PaymentProvider,
    string? PaymentIntentId,
    string? PaymentFailureReason,
    string? CancellationReason,
    string? RefundReason,
    string? ShippingCarrier,
    string? ShippingTrackingNumber,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime? PaidAt,
    DateTime? ProcessingStartedAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    DateTime? RefundedAt,
    IReadOnlyList<OrderItemDto> Items,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record CustomerOrderSearch(
    string CustomerId,
    int Page = 1,
    int PageSize = 20,
    OrderStatus? Status = null);

public sealed record AdminOrderSearch(
    int Page = 1,
    int PageSize = 20,
    string? CustomerId = null,
    OrderStatus? Status = null,
    string? OrderNumber = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null);
