using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Persistence.Orders.Configurations;

internal static class OrderConverters
{
    internal static readonly ValueConverter<OrderId, Guid> OrderId =
        new(id => id.Value, value => Domain.Orders.ValueObjects.OrderId.From(value));

    internal static readonly ValueConverter<OrderItemId, Guid> OrderItemId =
        new(id => id.Value, value => Domain.Orders.ValueObjects.OrderItemId.From(value));

    internal static readonly ValueConverter<CustomerId, string> CustomerId =
        new(id => id.Value, value => Domain.Orders.ValueObjects.CustomerId.From(value));

    internal static readonly ValueConverter<OrderNumber, string> OrderNumber =
        new(num => num.Value, value => Domain.Orders.ValueObjects.OrderNumber.From(value));

    internal static readonly ValueConverter<Currency, string> Currency =
        new(currency => currency.Code, value => Domain.Orders.ValueObjects.Currency.From(value));

    internal static readonly ValueConverter<DateTime, DateTime> UtcDateTime =
        new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    internal static readonly ValueConverter<DateTime?, DateTime?> NullableUtcDateTime =
        new(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null);
}
