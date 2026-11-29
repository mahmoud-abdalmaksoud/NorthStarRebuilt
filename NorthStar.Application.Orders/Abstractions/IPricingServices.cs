using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Abstractions;

public sealed record AvailableShippingMethod(
    string Code,
    string DisplayName,
    Money Cost,
    bool IsFree);

public interface IShippingCalculator
{
    IReadOnlyList<AvailableShippingMethod> GetAvailableMethods(Money subtotal);
    Result<ShippingSelection> Calculate(string? shippingMethodCode, Money subtotal);
}

public interface ITaxCalculator
{
    Money Calculate(Money taxableAmount, string? country, string? stateOrProvince);
}

public sealed record CouponEvaluationResult(string NormalizedCode, Money DiscountAmount);

public interface ICouponEvaluator
{
    Result<CouponEvaluationResult?> Evaluate(string? couponCode, Money subtotal, DateTime utcNow);
}

internal sealed class ConfiguredShippingCalculator(OrdersOptions options) : IShippingCalculator
{
    public IReadOnlyList<AvailableShippingMethod> GetAvailableMethods(Money subtotal)
    {
        var currency = subtotal.Currency;
        return options.ShippingMethods
            .Where(m => m.IsActive)
            .Select(m =>
            {
                var isFree = m.FreeOverSubtotal.HasValue && subtotal.Amount >= m.FreeOverSubtotal.Value;
                var cost = isFree ? Money.Zero(currency) : Money.From(m.Cost, currency);
                return new AvailableShippingMethod(m.Code.Trim().ToLowerInvariant(), m.DisplayName.Trim(), cost, isFree);
            })
            .ToArray();
    }

    public Result<ShippingSelection> Calculate(string? shippingMethodCode, Money subtotal)
    {
        var activeMethods = options.ShippingMethods.Where(m => m.IsActive).ToArray();
        if (activeMethods.Length == 0)
            return Result<ShippingSelection>.Failure(OrdersErrors.InvalidShippingMethod);

        ShippingMethodOption? selected;
        if (string.IsNullOrWhiteSpace(shippingMethodCode))
        {
            selected = activeMethods[0];
        }
        else
        {
            var normalized = shippingMethodCode.Trim();
            selected = activeMethods.FirstOrDefault(m =>
                string.Equals(m.Code.Trim(), normalized, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is null)
            return Result<ShippingSelection>.Failure(OrdersErrors.InvalidShippingMethod);

        var isFree = selected.FreeOverSubtotal.HasValue && subtotal.Amount >= selected.FreeOverSubtotal.Value;
        var cost = isFree ? Money.Zero(subtotal.Currency) : Money.From(selected.Cost, subtotal.Currency);
        return Result<ShippingSelection>.Success(ShippingSelection.Create(selected.Code, selected.DisplayName, cost));
    }
}

internal sealed class ConfiguredTaxCalculator(OrdersOptions options) : ITaxCalculator
{
    public Money Calculate(Money taxableAmount, string? country, string? stateOrProvince)
    {
        if (taxableAmount.Amount <= 0m || options.DefaultTaxRate <= 0m)
            return Money.Zero(taxableAmount.Currency);

        var tax = decimal.Round(taxableAmount.Amount * options.DefaultTaxRate, 2, MidpointRounding.ToEven);
        return Money.From(tax, taxableAmount.Currency);
    }
}

internal sealed class ConfiguredCouponEvaluator(OrdersOptions options) : ICouponEvaluator
{
    public Result<CouponEvaluationResult?> Evaluate(string? couponCode, Money subtotal, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(couponCode))
            return Result<CouponEvaluationResult?>.Success(null);

        var normalized = couponCode.Trim().ToUpperInvariant();
        var coupon = options.Coupons.FirstOrDefault(c =>
            c.IsActive && string.Equals(c.Code.Trim(), normalized, StringComparison.OrdinalIgnoreCase));

        if (coupon is null)
            return Result<CouponEvaluationResult?>.Failure(OrdersErrors.InvalidCoupon);

        if (coupon.ExpiresAtUtc.HasValue && utcNow >= DateTime.SpecifyKind(coupon.ExpiresAtUtc.Value, DateTimeKind.Utc))
            return Result<CouponEvaluationResult?>.Failure(OrdersErrors.CouponExpired);

        if (coupon.MinimumSubtotal.HasValue && subtotal.Amount < coupon.MinimumSubtotal.Value)
            return Result<CouponEvaluationResult?>.Failure(
                OrdersErrors.CouponMinimumNotMet(coupon.MinimumSubtotal.Value, subtotal.Currency.Code));

        var rawDiscount = coupon.DiscountType switch
        {
            CouponDiscountType.Percentage => decimal.Round(subtotal.Amount * (coupon.Value / 100m), 2, MidpointRounding.ToEven),
            CouponDiscountType.FixedAmount => decimal.Round(coupon.Value, 2, MidpointRounding.ToEven),
            _ => 0m
        };

        var cappedDiscount = Math.Min(Math.Max(rawDiscount, 0m), subtotal.Amount);
        return Result<CouponEvaluationResult?>.Success(
            new CouponEvaluationResult(normalized, Money.From(cappedDiscount, subtotal.Currency)));
    }
}
