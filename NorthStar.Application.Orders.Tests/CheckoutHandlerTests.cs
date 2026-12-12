using NorthStar.Application.Orders.Checkout;
using NorthStar.Domain.Orders.Enums;
using Xunit;

namespace NorthStar.Application.Orders.Tests;

public sealed class CheckoutHandlerTests
{
    [Fact]
    public async Task GetCheckoutSummary_calculates_authoritative_totals_coupon_free_shipping_and_tax()
    {
        await using var harness = new OrdersApplicationHarness();
        // Cart cached price was 50, but authoritative Catalog price is now 60 (qty 2 = 120 subtotal -> qualifies for WELCOME10 & free standard shipping >= 100)
        harness.SeedProductInCart(catalogPrice: 60m, cartCachedPrice: 50m, quantity: 2, availableStock: 5);

        var result = await harness.Sender.Send(new GetCheckoutSummaryQuery("customer-1", "standard", "welcome10"));

        Assert.True(result.IsSuccess);
        var summary = result.Value;
        Assert.Equal(120m, summary.Subtotal);
        Assert.Equal(12m, summary.DiscountAmount); // 10% of 120
        Assert.Equal(0m, summary.ShippingCost);    // Free standard shipping over 100
        Assert.Equal(8.64m, summary.TaxAmount);    // 8% of (120 - 12 = 108)
        Assert.Equal(116.64m, summary.TotalAmount);
        Assert.Equal("WELCOME10", summary.AppliedCouponCode);
        Assert.True(summary.CanPlaceOrder);
        Assert.True(summary.HasPriceChanges);
        Assert.Single(summary.Items);
        Assert.True(summary.Items[0].PriceChanged);
        Assert.Equal(60m, summary.Items[0].UnitPrice);
    }

    [Fact]
    public async Task Empty_cart_is_rejected_across_checkout_use_cases()
    {
        await using var harness = new OrdersApplicationHarness();

        var summary = await harness.Sender.Send(new GetCheckoutSummaryQuery("customer-1"));
        Assert.False(summary.IsSuccess);
        Assert.Contains(summary.Errors, e => e.Code == OrdersErrors.EmptyCart.Code);

        var validated = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.False(validated.IsSuccess);
        Assert.Contains(validated.Errors, e => e.Code == OrdersErrors.EmptyCart.Code);

        var placed = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "idem-empty", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.False(placed.IsSuccess);
        Assert.Contains(placed.Errors, e => e.Code == OrdersErrors.EmptyCart.Code);
    }

    [Fact]
    public async Task ValidateCheckout_rejects_invalid_address_invalid_coupon_expired_coupon_and_price_drift()
    {
        var options = new OrdersOptions
        {
            Coupons =
            [
                new() { Code = "EXPIRED", DiscountType = CouponDiscountType.FixedAmount, Value = 10m, ExpiresAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), IsActive = true },
                new() { Code = "BIGORDER", DiscountType = CouponDiscountType.FixedAmount, Value = 20m, MinimumSubtotal = 500m, IsActive = true }
            ]
        };
        await using var harness = new OrdersApplicationHarness(options);
        harness.SeedProductInCart(catalogPrice: 40m, quantity: 1, availableStock: 5);

        // Invalid address (empty recipient & postal code)
        var badAddress = new CheckoutAddressInput("", "123 St", null, "Cairo", null, "", "Egypt", null);
        var invalidAddrResult = await harness.Sender.Send(new ValidateCheckoutCommand("customer-1", badAddress, null, "standard"));
        Assert.False(invalidAddrResult.IsSuccess);
        Assert.All(invalidAddrResult.Errors, e => Assert.Equal(ErrorKind.Validation, e.Kind));

        // Unknown coupon
        var unknownCoupon = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", "NOPE"));
        Assert.False(unknownCoupon.IsSuccess);
        Assert.Contains(unknownCoupon.Errors, e => e.Code == OrdersErrors.InvalidCoupon.Code);

        // Expired coupon
        var expiredCoupon = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", "EXPIRED"));
        Assert.False(expiredCoupon.IsSuccess);
        Assert.Contains(expiredCoupon.Errors, e => e.Code == OrdersErrors.CouponExpired.Code);

        // Minimum subtotal not met
        var minNotMet = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", "BIGORDER"));
        Assert.False(minNotMet.IsSuccess);
        Assert.Contains(minNotMet.Errors, e => e.Code == "orders.coupon_minimum_not_met");

        // Price changed drift check (expected 40.00, actual 40 + 9.99 shipping + 3.20 tax = 53.19)
        var priceDrift = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null, ExpectedTotal: 40.00m));
        Assert.False(priceDrift.IsSuccess);
        Assert.Contains(priceDrift.Errors, e => e.Code == OrdersErrors.PriceChanged.Code);
    }

    [Fact]
    public async Task ValidateCheckout_rejects_insufficient_inventory_and_unavailable_product()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 50m, quantity: 5, availableStock: 2);

        var insufficient = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.False(insufficient.IsSuccess);
        Assert.Contains(insufficient.Errors, e => e.Code == OrdersErrors.InsufficientStock.Code);

        await using var harness2 = new OrdersApplicationHarness();
        harness2.SeedProductInCart(catalogPrice: 50m, quantity: 1, availableStock: 5, productActive: false);

        var unavailable = await harness2.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.False(unavailable.IsSuccess);
        Assert.Contains(unavailable.Errors, e => e.Code == OrdersErrors.ProductUnavailable.Code);
    }

    [Fact]
    public async Task PlaceOrder_succeeds_reserves_stock_creates_snapshot_initiates_payment_and_clears_cart()
    {
        await using var harness = new OrdersApplicationHarness();
        var (productId, variantId) = harness.SeedProductInCart(catalogPrice: 75m, cartCachedPrice: 10m, quantity: 2, availableStock: 5);

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "order-key-1", OrdersApplicationHarness.DefaultAddress(), null, "express", "WELCOME10"));

        Assert.True(result.IsSuccess);
        var placed = result.Value;
        Assert.Equal(OrderStatus.PendingPayment, placed.Order.Status);
        Assert.Equal(PaymentStatus.Pending, placed.Order.PaymentStatus);
        Assert.Equal(150m, placed.Order.Subtotal); // Ignores cart cached price of 10
        Assert.Equal(15m, placed.Order.DiscountAmount);
        Assert.Equal(24.99m, placed.Order.ShippingCost);
        Assert.Equal(10.80m, placed.Order.TaxAmount); // 8% of 135
        Assert.Equal(170.79m, placed.Order.TotalAmount);
        Assert.NotNull(placed.Order.ReservationId);
        Assert.Equal("simulated", placed.Payment.Provider);
        Assert.Equal(placed.Payment.PaymentIntentId, placed.Order.PaymentIntentId);

        var item = Assert.Single(placed.Order.Items);
        Assert.Equal(productId, item.ProductId);
        Assert.Equal(variantId, item.ProductVariantId);
        Assert.Equal("COAT-01-L-BLK", item.EffectiveSku);
        Assert.Equal("L", item.Size);
        Assert.Equal("Black", item.Color);

        Assert.Equal(1, harness.InventoryReservations.ReserveCalls);
        Assert.Equal(1, harness.PaymentGateway.CreateIntentCalls);
        Assert.Equal(1, harness.Cart.ClearCalls);
        Assert.Equal(0, harness.Cart.CountItems("customer-1"));
    }

    [Fact]
    public async Task Duplicate_PlaceOrder_replays_original_response_and_rejects_mismatched_payload()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);

        var firstCommand = new PlaceOrderCommand(
            "customer-1", "idem-123", OrdersApplicationHarness.DefaultAddress(), null, "standard");

        var first = await harness.Sender.Send(firstCommand);
        Assert.True(first.IsSuccess);

        // Replay exact same key & payload (even though cart is now empty!)
        var replay = await harness.Sender.Send(firstCommand);
        Assert.True(replay.IsSuccess);
        Assert.Equal(first.Value.Order.Id, replay.Value.Order.Id);
        Assert.Equal(first.Value.Payment.PaymentIntentId, replay.Value.Payment.PaymentIntentId);
        Assert.Single(harness.OrdersStore.Orders);
        Assert.Equal(1, harness.InventoryReservations.ReserveCalls);
        Assert.Equal(1, harness.PaymentGateway.CreateIntentCalls);

        // Reuse same key with DIFFERENT payload (express shipping) -> 409 HashMismatch
        var mismatched = await harness.Sender.Send(firstCommand with { ShippingMethodCode = "express" });
        Assert.False(mismatched.IsSuccess);
        Assert.Contains(mismatched.Errors, e => e.Code == OrdersErrors.IdempotencyKeyMismatch.Code);
    }

    [Fact]
    public async Task PlaceOrder_when_inventory_reservation_fails_does_not_create_order_or_clear_cart()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);
        harness.InventoryReservations.FailReserveWithInsufficientStock = true;

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "idem-inv-fail", OrdersApplicationHarness.DefaultAddress(), null, "standard"));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == OrdersErrors.InsufficientStock.Code);
        Assert.Empty(harness.OrdersStore.Orders);
        Assert.Equal(0, harness.PaymentGateway.CreateIntentCalls);
        Assert.Equal(0, harness.Cart.ClearCalls);
        Assert.Equal(1, harness.Cart.CountItems("customer-1"));
    }

    [Fact]
    public async Task PlaceOrder_when_order_persistence_fails_compensates_by_releasing_inventory_reservation()
    {
        await using var harness = new OrdersApplicationHarness(new OrdersOptions { MaxConcurrencyRetries = 1 });
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);
        harness.OrdersStore.FailNextCommit = true;

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "idem-db-fail", OrdersApplicationHarness.DefaultAddress(), null, "standard"));

        Assert.False(result.IsSuccess);
        Assert.Empty(harness.OrdersStore.Orders);
        Assert.Equal(1, harness.InventoryReservations.ReserveCalls);
        Assert.Equal(1, harness.InventoryReservations.ReleaseCalls);
        Assert.Equal(0, harness.PaymentGateway.CreateIntentCalls);
        Assert.Equal(0, harness.Cart.ClearCalls);
    }

    [Fact]
    public async Task PlaceOrder_when_payment_initiation_fails_marks_order_failed_releases_stock_and_preserves_cart()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);
        harness.PaymentGateway.FailCreatePaymentIntent = true;

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "idem-pay-fail", OrdersApplicationHarness.DefaultAddress(), null, "standard"));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == OrdersErrors.PaymentInitiationFailed.Code);

        var order = Assert.Single(harness.OrdersStore.Orders.Values);
        Assert.Equal(OrderStatus.PaymentFailed, order.Status);
        Assert.Equal(PaymentStatus.Failed, order.PaymentStatus);
        Assert.Equal(1, harness.InventoryReservations.ReleaseCalls);
        Assert.Contains(order.ReservationId!.Value, harness.InventoryReservations.ReleasedReservationIds);
        Assert.Equal(0, harness.Cart.ClearCalls);
        Assert.Equal(1, harness.Cart.CountItems("customer-1"));
    }

    [Fact]
    public async Task Checkout_uses_single_warehouse_fulfillable_stock_when_stock_is_split_across_warehouses()
    {
        await using var harness = new OrdersApplicationHarness();
        // 6 total units split across two warehouses (max 3 in any single warehouse), customer wants 5
        harness.SeedProductInCart(catalogPrice: 50m, quantity: 5, availableStock: 6, maxSingleWarehouseAvailable: 3);

        var summary = await harness.Sender.Send(new GetCheckoutSummaryQuery("customer-1", "standard"));
        Assert.True(summary.IsSuccess);
        Assert.False(summary.Value.CanPlaceOrder);
        Assert.Equal(3, summary.Value.Items[0].AvailableQuantity);
        Assert.False(summary.Value.Items[0].IsAvailable);

        var validated = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.False(validated.IsSuccess);
        Assert.Contains(validated.Errors, e => e.Code == OrdersErrors.InsufficientStock.Code);
    }

    [Fact]
    public async Task PlaceOrder_when_finalizing_payment_intent_fails_cancels_intent_marks_failed_releases_stock_and_preserves_cart()
    {
        await using var harness = new OrdersApplicationHarness(new OrdersOptions { MaxConcurrencyRetries = 1 });
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);
        // Commit #1 = Order.Create succeeds; Commit #2 = AttachPaymentIntent + StageCompleted fails
        harness.OrdersStore.FailOnCommitAttempt = 2;

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "idem-finalize-fail", OrdersApplicationHarness.DefaultAddress(), null, "standard"));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == OrdersErrors.ConcurrentModification.Code);

        var order = Assert.Single(harness.OrdersStore.Orders.Values);
        Assert.Equal(OrderStatus.PaymentFailed, order.Status);
        Assert.Equal(PaymentStatus.Failed, order.PaymentStatus);
        Assert.Equal(1, harness.PaymentGateway.CreateIntentCalls);
        Assert.Equal(1, harness.PaymentGateway.CancelIntentCalls);
        Assert.Equal(1, harness.InventoryReservations.ReleaseCalls);
        Assert.Equal(0, harness.Cart.ClearCalls);
        Assert.Equal(1, harness.Cart.CountItems("customer-1"));

        var idem = harness.IdempotencyStore.GetRecord("customer-1", "idem-finalize-fail");
        Assert.NotNull(idem);
        Assert.Equal(Abstractions.CheckoutIdempotencyStatus.Failed, idem!.Status);
    }

    [Fact]
    public async Task PlaceOrder_reclaims_stale_InProgress_idempotency_lease_after_timeout()
    {
        var options = new OrdersOptions { IdempotencyLeaseTimeoutMinutes = 5, MaxConcurrencyRetries = 1 };
        await using var harness = new OrdersApplicationHarness(options);
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);

        var command = new PlaceOrderCommand(
            "customer-1", "idem-crashed-key", OrdersApplicationHarness.DefaultAddress(), null, "standard");

        // Simulate a crashed checkout: lock is acquired as InProgress and never transitions to Failed/Completed
        harness.InventoryReservations.FailReserveWithInsufficientStock = true;
        harness.IdempotencyStore.IgnoreNextMarkFailed = true;
        var crashed = await harness.Sender.Send(command);
        Assert.False(crashed.IsSuccess);
        harness.InventoryReservations.FailReserveWithInsufficientStock = false;

        // Within lease window (2 min) -> rejected as InProgress
        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var activeLock = await harness.Sender.Send(command);
        Assert.False(activeLock.IsSuccess);
        Assert.Contains(activeLock.Errors, e => e.Code == OrdersErrors.CheckoutInProgress.Code);

        // Past lease window (6 min total) -> reclaimed and succeeds
        harness.Time.Advance(TimeSpan.FromMinutes(4));
        var recovered = await harness.Sender.Send(command);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(OrderStatus.PendingPayment, recovered.Value.Order.Status);
    }

    [Fact]
    public async Task PlaceOrder_with_CashOnDelivery_bypasses_Stripe_gateway_fulfills_reservation_and_keeps_payment_pending()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 2, availableStock: 10);

        var result = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1",
            "idem-cod-001",
            OrdersApplicationHarness.DefaultAddress(),
            null,
            "standard",
            PaymentMethod: "cashOnDelivery"));

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentMethod.CashOnDelivery, result.Value.Order.PaymentMethod);
        Assert.Equal(OrderStatus.PendingPayment, result.Value.Order.Status);
        Assert.Equal(PaymentStatus.Pending, result.Value.Order.PaymentStatus);
        Assert.Equal("cash_on_delivery", result.Value.Order.PaymentProvider);
        Assert.Equal(PaymentMethod.CashOnDelivery, result.Value.Payment.PaymentMethod);
        Assert.Equal("cash_on_delivery", result.Value.Payment.Provider);
        Assert.Equal("pending", result.Value.Payment.Status);
        Assert.Null(result.Value.Payment.CheckoutUrl);
        Assert.Null(result.Value.Payment.SessionId);

        // Must NOT invoke Stripe / IPaymentGateway
        Assert.Equal(0, harness.PaymentGateway.CreateIntentCalls);
        // Stock reserved and immediately committed/fulfilled so 15-min hold does not auto-cancel COD order
        Assert.Equal(1, harness.InventoryReservations.ReserveCalls);
        Assert.Equal(1, harness.InventoryReservations.FulfillCalls);
        Assert.Equal(1, harness.Cart.ClearCalls);

        // Duplicate idempotency replay with same payload returns cached COD order without duplicating
        var replay = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1",
            "idem-cod-001",
            OrdersApplicationHarness.DefaultAddress(),
            null,
            "standard",
            PaymentMethod: "cashOnDelivery"));
        Assert.True(replay.IsSuccess);
        Assert.Equal(result.Value.Order.Id, replay.Value.Order.Id);
        Assert.Single(harness.OrdersStore.Orders);

        // Reusing idempotency key with a different payment method fails with hash mismatch
        var mismatch = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1",
            "idem-cod-001",
            OrdersApplicationHarness.DefaultAddress(),
            null,
            "standard",
            PaymentMethod: "stripe"));
        Assert.False(mismatch.IsSuccess);
        Assert.Contains(mismatch.Errors, e => e.Code == OrdersErrors.IdempotencyKeyMismatch.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bitcoin")]
    [InlineData("paypal")]
    [InlineData("1")]
    public async Task Checkout_rejects_invalid_payment_methods(string invalidMethod)
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart(catalogPrice: 60m, quantity: 1, availableStock: 5);

        var validateRes = await harness.Sender.Send(new ValidateCheckoutCommand(
            "customer-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", PaymentMethod: invalidMethod));
        Assert.False(validateRes.IsSuccess);
        Assert.Contains(validateRes.Errors, e => e.Kind == ErrorKind.Validation && e.Field == "PaymentMethod");

        var placeRes = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", $"idem-bad-{invalidMethod.Length}", OrdersApplicationHarness.DefaultAddress(), null, "standard", PaymentMethod: invalidMethod));
        Assert.False(placeRes.IsSuccess);
        Assert.Contains(placeRes.Errors, e => e.Kind == ErrorKind.Validation && e.Field == "PaymentMethod");
        Assert.Equal(0, harness.PaymentGateway.CreateIntentCalls);
        Assert.Empty(harness.OrdersStore.Orders);
    }
}
