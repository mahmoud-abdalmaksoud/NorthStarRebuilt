using NorthStar.Domain.Orders.Common;

namespace NorthStar.Domain.Orders.ValueObjects;

public sealed record Address
{
    public const int RecipientNameMaxLength = 150;
    public const int Line1MaxLength = 200;
    public const int Line2MaxLength = 200;
    public const int CityMaxLength = 100;
    public const int StateOrProvinceMaxLength = 100;
    public const int PostalCodeMaxLength = 32;
    public const int CountryMaxLength = 100;
    public const int PhoneMaxLength = 32;

    private Address()
    {
        RecipientName = null!;
        Line1 = null!;
        City = null!;
        PostalCode = null!;
        Country = null!;
    }

    private Address(
        string recipientName,
        string line1,
        string? line2,
        string city,
        string? stateOrProvince,
        string postalCode,
        string country,
        string? phone)
    {
        RecipientName = recipientName;
        Line1 = line1;
        Line2 = line2;
        City = city;
        StateOrProvince = stateOrProvince;
        PostalCode = postalCode;
        Country = country;
        Phone = phone;
    }

    public string RecipientName { get; private set; }
    public string Line1 { get; private set; }
    public string? Line2 { get; private set; }
    public string City { get; private set; }
    public string? StateOrProvince { get; private set; }
    public string PostalCode { get; private set; }
    public string Country { get; private set; }
    public string? Phone { get; private set; }

    public static Address Create(
        string recipientName,
        string line1,
        string city,
        string postalCode,
        string country,
        string? line2 = null,
        string? stateOrProvince = null,
        string? phone = null) =>
        new(
            OrdersAggregateRoot.ValidateRequiredText(recipientName, RecipientNameMaxLength, nameof(recipientName)),
            OrdersAggregateRoot.ValidateRequiredText(line1, Line1MaxLength, nameof(line1)),
            OrdersAggregateRoot.ValidateOptionalText(line2, Line2MaxLength, nameof(line2)),
            OrdersAggregateRoot.ValidateRequiredText(city, CityMaxLength, nameof(city)),
            OrdersAggregateRoot.ValidateOptionalText(stateOrProvince, StateOrProvinceMaxLength, nameof(stateOrProvince)),
            OrdersAggregateRoot.ValidateRequiredText(postalCode, PostalCodeMaxLength, nameof(postalCode)),
            OrdersAggregateRoot.ValidateRequiredText(country, CountryMaxLength, nameof(country)),
            OrdersAggregateRoot.ValidateOptionalText(phone, PhoneMaxLength, nameof(phone)));
}
