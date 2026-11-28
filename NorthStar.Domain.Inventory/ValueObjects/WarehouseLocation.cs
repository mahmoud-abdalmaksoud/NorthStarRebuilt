namespace NorthStar.Domain.Inventory.ValueObjects;

public sealed record WarehouseLocation
{
    public const int AddressLineMaxLength = 200;
    public const int CityMaxLength = 100;
    public const int StateOrProvinceMaxLength = 100;
    public const int PostalCodeMaxLength = 32;
    public const int CountryMaxLength = 100;

    private WarehouseLocation()
    {
        AddressLine = null!;
        City = null!;
        Country = null!;
    }

    private WarehouseLocation(string addressLine, string city, string country,
        string? stateOrProvince, string? postalCode)
    {
        AddressLine = addressLine;
        City = city;
        Country = country;
        StateOrProvince = stateOrProvince;
        PostalCode = postalCode;
    }

    public string AddressLine { get; private set; }
    public string City { get; private set; }
    public string? StateOrProvince { get; private set; }
    public string? PostalCode { get; private set; }
    public string Country { get; private set; }

    public static WarehouseLocation Create(string addressLine, string city, string country,
        string? stateOrProvince = null, string? postalCode = null)
    {
        var normalizedAddress = NormalizeRequired(addressLine, AddressLineMaxLength, nameof(addressLine));
        var normalizedCity = NormalizeRequired(city, CityMaxLength, nameof(city));
        var normalizedCountry = NormalizeRequired(country, CountryMaxLength, nameof(country));
        var normalizedState = NormalizeOptional(stateOrProvince, StateOrProvinceMaxLength, nameof(stateOrProvince));
        var normalizedPostal = NormalizeOptional(postalCode, PostalCodeMaxLength, nameof(postalCode));

        return new(normalizedAddress, normalizedCity, normalizedCountry, normalizedState, normalizedPostal);
    }

    private static string NormalizeRequired(string value, int maxLength, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentOutOfRangeException(paramName, $"Value cannot exceed {maxLength} characters.");
        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentOutOfRangeException(paramName, $"Value cannot exceed {maxLength} characters.");
        return normalized;
    }
}
