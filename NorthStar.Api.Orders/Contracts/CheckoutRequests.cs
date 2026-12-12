using NorthStar.Application.Orders.Checkout;

namespace NorthStar.Api.Orders.Contracts;

public sealed record AddressRequest(
    string RecipientName,
    string Line1,
    string? Line2,
    string City,
    string? StateOrProvince,
    string PostalCode,
    string Country,
    string? Phone)
{
    public CheckoutAddressInput ToInput() => new(
        RecipientName, Line1, Line2, City, StateOrProvince, PostalCode, Country, Phone);
}

public sealed record ValidateCheckoutRequest(
    AddressRequest ShippingAddress,
    AddressRequest? BillingAddress,
    string ShippingMethodCode,
    string? CouponCode = null,
    decimal? ExpectedTotal = null,
    string? PaymentMethod = null);

public sealed record PlaceOrderRequest(
    AddressRequest ShippingAddress,
    AddressRequest? BillingAddress,
    string ShippingMethodCode,
    string? CouponCode = null,
    decimal? ExpectedTotal = null,
    string? PaymentMethod = null);
