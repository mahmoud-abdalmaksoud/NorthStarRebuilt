using NorthStar.Domain.Orders.Common;

namespace NorthStar.Domain.Orders.ValueObjects;

public sealed record ShippingSelection
{
    public const int MethodCodeMaxLength = 64;
    public const int DisplayNameMaxLength = 128;

    private ShippingSelection(string methodCode, string displayName, Money cost)
    {
        MethodCode = methodCode;
        DisplayName = displayName;
        Cost = cost;
    }

    public string MethodCode { get; }
    public string DisplayName { get; }
    public Money Cost { get; }

    public static ShippingSelection Create(string methodCode, string displayName, Money cost)
    {
        var normalizedCode = OrdersAggregateRoot.ValidateRequiredText(methodCode, MethodCodeMaxLength, nameof(methodCode))
            .ToLowerInvariant();
        var normalizedName = OrdersAggregateRoot.ValidateRequiredText(displayName, DisplayNameMaxLength, nameof(displayName));
        var validatedCost = Money.From(cost.Amount, cost.Currency);

        return new(normalizedCode, normalizedName, validatedCost);
    }
}
