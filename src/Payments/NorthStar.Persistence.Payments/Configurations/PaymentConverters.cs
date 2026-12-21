using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Persistence.Payments.Configurations;

internal static class PaymentConverters
{
    internal static readonly ValueConverter<PaymentId, Guid> PaymentId = new(
        id => id.Value,
        value => Domain.Payments.ValueObjects.PaymentId.From(value));

    internal static readonly ValueConverter<Currency, string> Currency = new(
        currency => currency.Code,
        value => Domain.Payments.ValueObjects.Currency.From(value));

    internal static readonly ValueConverter<DateTime, DateTime> UtcDateTime = new(
        value => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    internal static readonly ValueConverter<DateTime?, DateTime?> NullableUtcDateTime = new(
        value => value.HasValue
            ? (value.Value.Kind == DateTimeKind.Utc ? value.Value : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc))
            : null,
        value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null);
}
