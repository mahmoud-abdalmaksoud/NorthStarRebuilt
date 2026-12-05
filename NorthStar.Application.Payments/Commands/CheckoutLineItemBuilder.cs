using System.Globalization;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Commands;

internal static class CheckoutLineItemBuilder
{
    internal static IReadOnlyList<CheckoutLineItemRequest> Build(OrderPaymentSnapshot snapshot)
    {
        var currency = Currency.From(snapshot.Currency);
        var expectedTotal = Money.From(snapshot.TotalAmount, currency);

        if (snapshot.DiscountAmount == 0m && snapshot.Items.Count > 0)
        {
            var itemized = new List<CheckoutLineItemRequest>(snapshot.Items.Count + 2);
            decimal runningTotal = 0m;

            foreach (var item in snapshot.Items)
            {
                var unitMoney = Money.From(item.UnitPrice, currency);
                itemized.Add(new CheckoutLineItemRequest(item.Name, item.Description, unitMoney, item.Quantity));
                runningTotal += unitMoney.Amount * item.Quantity;
            }

            if (snapshot.ShippingCost > 0m)
            {
                var shippingMoney = Money.From(snapshot.ShippingCost, currency);
                var shippingName = string.IsNullOrWhiteSpace(snapshot.ShippingMethodName)
                    ? "Shipping"
                    : $"Shipping — {snapshot.ShippingMethodName}";
                itemized.Add(new CheckoutLineItemRequest(shippingName, null, shippingMoney, 1));
                runningTotal += shippingMoney.Amount;
            }

            if (snapshot.TaxAmount > 0m)
            {
                var taxMoney = Money.From(snapshot.TaxAmount, currency);
                itemized.Add(new CheckoutLineItemRequest("Tax", null, taxMoney, 1));
                runningTotal += taxMoney.Amount;
            }

            if (decimal.Round(runningTotal, currency.DecimalPlaces, MidpointRounding.AwayFromZero) == expectedTotal.Amount)
                return itemized;
        }

        var itemSummary = snapshot.Items.Count > 0
            ? string.Join(", ", snapshot.Items.Take(5).Select(i => $"{i.Quantity}x {i.Name}"))
            : "Order items";
        if (snapshot.Items.Count > 5)
            itemSummary += $" (+{snapshot.Items.Count - 5} more)";

        var discountText = snapshot.DiscountAmount > 0m
            ? string.Format(
                CultureInfo.InvariantCulture,
                ", Discount -{0:0.00} {1}{2}",
                snapshot.DiscountAmount,
                currency.Code,
                string.IsNullOrWhiteSpace(snapshot.CouponCode) ? string.Empty : $" ({snapshot.CouponCode})")
            : string.Empty;

        var description = string.Format(
            CultureInfo.InvariantCulture,
            "{0} | Subtotal {1:0.00} {2}{3}, Shipping {4:0.00} {2}, Tax {5:0.00} {2}",
            itemSummary,
            snapshot.Subtotal,
            currency.Code,
            discountText,
            snapshot.ShippingCost,
            snapshot.TaxAmount);

        if (description.Length > 450)
            description = description[..447] + "...";

        return
        [
            new CheckoutLineItemRequest(
                $"Order {snapshot.OrderNumber}",
                description,
                expectedTotal,
                1)
        ];
    }
}
