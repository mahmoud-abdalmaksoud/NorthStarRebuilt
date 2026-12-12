using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Application.Orders.Checkout;

public sealed record CheckoutAddressInput(
    string RecipientName,
    string Line1,
    string? Line2,
    string City,
    string? StateOrProvince,
    string PostalCode,
    string Country,
    string? Phone);

public sealed record CheckoutShippingMethodDto(
    string Code,
    string DisplayName,
    decimal Cost,
    bool IsFree);

public sealed record CheckoutItemDto(
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string ProductSku,
    string? VariantSku,
    string? Size,
    string? Color,
    string? ImageUrl,
    int Quantity,
    decimal UnitPrice,
    decimal? CartUnitPrice,
    decimal LineTotal,
    int AvailableQuantity,
    bool IsAvailable,
    bool PriceChanged,
    string? AvailabilityIssue);

public sealed record CheckoutSummaryDto(
    IReadOnlyList<CheckoutItemDto> Items,
    string ShippingMethodCode,
    string ShippingMethodName,
    string? AppliedCouponCode,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    bool CanPlaceOrder,
    bool HasPriceChanges,
    IReadOnlyList<CheckoutShippingMethodDto> AvailableShippingMethods);

public sealed record CheckoutValidationResultDto(
    bool IsValid,
    CheckoutSummaryDto Summary);

public sealed record PaymentInitiationDto(
    string Provider,
    string PaymentIntentId,
    string? ClientSecret,
    string Status,
    string? CheckoutUrl = null,
    string? SessionId = null,
    DateTime? ExpiresAtUtc = null,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record PlaceOrderResultDto(
    OrderDetailsDto Order,
    PaymentInitiationDto Payment);
