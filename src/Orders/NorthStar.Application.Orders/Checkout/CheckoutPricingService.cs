using NorthStar.Application.Cart.Contracts;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Checkout;

internal sealed record EvaluatedCheckout(
    CheckoutSummaryDto Summary,
    IReadOnlyList<OrderItemDraft> OrderItemDrafts,
    ShippingSelection ShippingSelection,
    Money Subtotal,
    Money DiscountAmount,
    Money TaxAmount,
    Money TotalAmount,
    string? NormalizedCouponCode,
    bool HasUnavailableProducts,
    bool HasInsufficientStock);

/// <summary>
/// Server-side authoritative checkout evaluator shared across GetCheckoutSummary, ValidateCheckout, and PlaceOrder.
/// Never trusts client-provided prices, discounts, shipping costs, taxes, or totals.
/// </summary>
internal sealed class CheckoutPricingService(
    ICartCheckoutService cartService,
    IOrderProductCatalog catalog,
    IInventoryAvailabilityService inventory,
    IShippingCalculator shippingCalculator,
    ITaxCalculator taxCalculator,
    ICouponEvaluator couponEvaluator,
    OrdersOptions options,
    TimeProvider timeProvider)
{
    public async Task<Result<EvaluatedCheckout>> EvaluateAsync(
        string customerId,
        string? shippingMethodCode,
        string? couponCode,
        string? shippingCountry,
        string? shippingStateOrProvince,
        decimal? expectedTotal,
        bool requireAllItemsAvailable,
        CancellationToken cancellationToken)
    {
        var cart = await cartService.GetCartSnapshotAsync(customerId, cancellationToken);
        if (cart.Items.Count == 0)
            return Result<EvaluatedCheckout>.Failure(OrdersErrors.EmptyCart);

        var productIds = cart.Items.Select(item => item.ProductId).Distinct().ToArray();
        var products = await catalog.GetProductsAsync(productIds, cancellationToken);
        var availability = await inventory.GetAvailabilityAsync(productIds, cancellationToken);

        var currency = Currency.From(options.Currency);
        var summaryItems = new List<CheckoutItemDto>(cart.Items.Count);
        var drafts = new List<OrderItemDraft>(cart.Items.Count);
        var subtotal = Money.Zero(currency);
        var hasUnavailableProducts = false;
        var hasInsufficientStock = false;
        var hasPriceChanges = false;

        foreach (var cartItem in cart.Items)
        {
            products.TryGetValue(cartItem.ProductId, out var product);
            var offer = product?.Offers.FirstOrDefault(o => o.VariantId == cartItem.VariantId);
            var productAvailable = product is { IsActive: true } && offer is { IsActive: true };

            var stockKey = new ProductStockKey(cartItem.ProductId, cartItem.VariantId);
            var availableQty = availability.TryGetValue(stockKey, out var stock) ? stock.FulfillableAvailable : 0;
            var inStock = availableQty >= cartItem.Quantity;

            var authoritativePrice = Money.From(offer?.UnitPrice ?? cartItem.CachedUnitPrice, currency);
            var lineTotal = authoritativePrice * cartItem.Quantity;
            var priceChanged = offer is not null && authoritativePrice.Amount != decimal.Round(cartItem.CachedUnitPrice, 2, MidpointRounding.ToEven);
            if (priceChanged)
                hasPriceChanges = true;

            string? issue = null;
            if (!productAvailable)
            {
                hasUnavailableProducts = true;
                issue = "Product or variant is no longer available.";
            }
            else if (!inStock)
            {
                hasInsufficientStock = true;
                issue = availableQty == 0
                    ? "Item is currently out of stock."
                    : $"Insufficient stock. Only {availableQty} available.";
            }

            var isAvailable = productAvailable && inStock;

            summaryItems.Add(new CheckoutItemDto(
                cartItem.ProductId,
                cartItem.VariantId,
                product?.Name ?? "Unavailable Product",
                product?.Sku ?? string.Empty,
                offer?.VariantSku,
                offer?.Size,
                offer?.Color,
                product?.ImageUrl,
                cartItem.Quantity,
                authoritativePrice.Amount,
                cartItem.CachedUnitPrice,
                lineTotal.Amount,
                availableQty,
                isAvailable,
                priceChanged,
                issue));

            subtotal += lineTotal;

            if (product is not null && productAvailable)
            {
                var snapshot = ProductSnapshot.Create(
                    product.Id,
                    offer!.VariantId,
                    product.Name,
                    product.Sku,
                    offer.VariantSku,
                    offer.Size,
                    offer.Color,
                    product.ImageUrl,
                    product.CategoryId,
                    product.CategoryName);

                drafts.Add(new OrderItemDraft(snapshot, authoritativePrice, cartItem.Quantity));
            }
        }

        if (requireAllItemsAvailable)
        {
            if (hasUnavailableProducts)
                return Result<EvaluatedCheckout>.Failure(OrdersErrors.ProductUnavailable);
            if (hasInsufficientStock)
                return Result<EvaluatedCheckout>.Failure(OrdersErrors.InsufficientStock);
        }

        var shippingResult = shippingCalculator.Calculate(shippingMethodCode, subtotal);
        if (!shippingResult.IsSuccess)
            return Result<EvaluatedCheckout>.Failure(shippingResult.Errors);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var couponResult = couponEvaluator.Evaluate(couponCode, subtotal, now);
        if (!couponResult.IsSuccess)
            return Result<EvaluatedCheckout>.Failure(couponResult.Errors);

        var discount = couponResult.Value?.DiscountAmount ?? Money.Zero(currency);
        var normalizedCoupon = couponResult.Value?.NormalizedCode;
        var taxable = subtotal - discount;
        var tax = taxCalculator.Calculate(taxable, shippingCountry, shippingStateOrProvince);
        var shippingSelection = shippingResult.Value;
        var total = taxable + shippingSelection.Cost + tax;

        if (expectedTotal.HasValue)
        {
            var expectedRounded = decimal.Round(expectedTotal.Value, 2, MidpointRounding.ToEven);
            if (expectedRounded != total.Amount)
                return Result<EvaluatedCheckout>.Failure(OrdersErrors.PriceChanged);
        }

        var availableMethods = shippingCalculator.GetAvailableMethods(subtotal)
            .Select(m => new CheckoutShippingMethodDto(m.Code, m.DisplayName, m.Cost.Amount, m.IsFree))
            .ToArray();

        var canPlaceOrder = !hasUnavailableProducts && !hasInsufficientStock;
        var summary = new CheckoutSummaryDto(
            summaryItems,
            shippingSelection.MethodCode,
            shippingSelection.DisplayName,
            normalizedCoupon,
            subtotal.Amount,
            discount.Amount,
            shippingSelection.Cost.Amount,
            tax.Amount,
            total.Amount,
            currency.Code,
            canPlaceOrder,
            hasPriceChanges,
            availableMethods);

        return Result<EvaluatedCheckout>.Success(new EvaluatedCheckout(
            summary,
            drafts,
            shippingSelection,
            subtotal,
            discount,
            tax,
            total,
            normalizedCoupon,
            hasUnavailableProducts,
            hasInsufficientStock));
    }
}
