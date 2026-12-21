using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.Events;
using NorthStar.Domain.Orders.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Orders.Tests;

public sealed class OrderTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Currency Usd = Currency.Usd;

    private static Address SampleAddress() =>
        Address.Create("Jane Doe", "123 Nile St", "Cairo", "11511", "Egypt", stateOrProvince: "Cairo");

    private static OrderItemDraft SampleItem(Guid? productId = null, Guid? variantId = null, decimal price = 50m, int qty = 2) =>
        new(
            ProductSnapshot.Create(productId ?? Guid.NewGuid(), variantId, "Winter Coat", "COAT-01",
                variantId.HasValue ? "COAT-01-L" : null, variantId.HasValue ? "L" : null, variantId.HasValue ? "Black" : null),
            Money.From(price, Usd),
            qty);

    private static Order CreateSampleOrder(
        IReadOnlyCollection<OrderItemDraft>? items = null,
        decimal discount = 10m,
        decimal shipping = 9.99m,
        decimal tax = 7.20m,
        string? coupon = "welcome10")
    {
        var id = OrderId.New();
        return Order.Create(
            id,
            OrderNumber.Generate(Now, id.Value),
            CustomerId.From("customer-1"),
            items ?? [SampleItem(price: 50m, qty: 2)],
            SampleAddress(),
            billingAddress: null,
            ShippingSelection.Create("standard", "Standard Shipping", Money.From(shipping, Usd)),
            Money.From(discount, Usd),
            Money.From(tax, Usd),
            coupon,
            Now);
    }

    [Fact]
    public void Create_calculates_totals_normalizes_coupon_and_raises_OrderCreatedDomainEvent()
    {
        var order = CreateSampleOrder(
            items: [SampleItem(price: 40m, qty: 2), SampleItem(price: 20m, qty: 1)],
            discount: 10m,
            shipping: 9.99m,
            tax: 7.20m,
            coupon: " welcome10 ");

        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        Assert.Equal(PaymentStatus.Pending, order.PaymentStatus);
        Assert.Equal(100m, order.Subtotal.Amount);
        Assert.Equal(10m, order.DiscountAmount.Amount);
        Assert.Equal(9.99m, order.ShippingCost.Amount);
        Assert.Equal(7.20m, order.TaxAmount.Amount);
        Assert.Equal(107.19m, order.TotalAmount.Amount);
        Assert.Equal("WELCOME10", order.CouponCode);
        Assert.Equal(2, order.Items.Count);
        Assert.Equal(80m, order.Items[0].LineTotal.Amount);

        var createdEvent = Assert.Single(order.DomainEvents);
        var typed = Assert.IsType<OrderCreatedDomainEvent>(createdEvent);
        Assert.Equal(order.Id, typed.OrderId);
        Assert.Equal(order.TotalAmount, typed.TotalAmount);
    }

    [Fact]
    public void Create_enforces_domain_invariants()
    {
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        // Empty items
        Assert.Throws<ArgumentException>(() => CreateSampleOrder(items: []));

        // Duplicate (ProductId, VariantId) lines
        Assert.Throws<InvalidOperationException>(() => CreateSampleOrder(items:
        [
            SampleItem(productId, variantId, 20m, 1),
            SampleItem(productId, variantId, 20m, 2)
        ]));

        // Discount exceeding subtotal
        Assert.Throws<InvalidOperationException>(() => CreateSampleOrder(items: [SampleItem(price: 25m, qty: 1)], discount: 30m));

        // Currency mismatch
        var id = OrderId.New();
        Assert.Throws<ArgumentException>(() => Order.Create(
            id,
            OrderNumber.Generate(Now, id.Value),
            CustomerId.From("customer-1"),
            [new OrderItemDraft(ProductSnapshot.Create(Guid.NewGuid(), null, "Item", "SKU"), Money.From(10m, Currency.From("EUR")), 1)],
            SampleAddress(),
            null,
            ShippingSelection.Create("standard", "Standard", Money.From(5m, Usd)),
            Money.Zero(Usd),
            Money.Zero(Usd),
            null,
            Now));
    }

    [Fact]
    public void Full_happy_lifecycle_transitions_and_events_succeed()
    {
        var order = CreateSampleOrder();
        order.ClearDomainEvents();

        var reservationId = Guid.NewGuid();
        order.AttachReservation(reservationId, Now.AddMinutes(15), Now.AddSeconds(1));
        Assert.Equal(reservationId, order.ReservationId);

        order.AttachPaymentIntent("simulated", "pi_123", Now.AddSeconds(2));
        Assert.Equal("pi_123", order.PaymentIntentId);

        order.MarkAsPaid("pi_123", Now.AddSeconds(10));
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(PaymentStatus.Captured, order.PaymentStatus);
        Assert.NotNull(order.PaidAt);
        Assert.IsType<OrderPaidDomainEvent>(Assert.Single(order.DomainEvents));
        order.ClearDomainEvents();

        order.StartProcessing(Now.AddMinutes(1));
        Assert.Equal(OrderStatus.Processing, order.Status);
        Assert.NotNull(order.ProcessingStartedAt);
        Assert.IsType<OrderProcessingStartedDomainEvent>(Assert.Single(order.DomainEvents));
        order.ClearDomainEvents();

        order.MarkAsShipped("DHL", "TRK-999", Now.AddHours(1));
        Assert.Equal(OrderStatus.Shipped, order.Status);
        Assert.Equal("DHL", order.ShippingCarrier);
        Assert.Equal("TRK-999", order.ShippingTrackingNumber);
        Assert.NotNull(order.ShippedAt);
        Assert.IsType<OrderShippedDomainEvent>(Assert.Single(order.DomainEvents));
        order.ClearDomainEvents();

        order.MarkAsDelivered(Now.AddDays(2));
        Assert.Equal(OrderStatus.Delivered, order.Status);
        Assert.NotNull(order.DeliveredAt);
        Assert.IsType<OrderDeliveredDomainEvent>(Assert.Single(order.DomainEvents));
        order.ClearDomainEvents();

        order.MarkAsRefunded("Customer returned item.", Now.AddDays(3));
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(PaymentStatus.Refunded, order.PaymentStatus);
        Assert.Equal("Customer returned item.", order.RefundReason);
        Assert.IsType<OrderRefundedDomainEvent>(Assert.Single(order.DomainEvents));
    }

    [Fact]
    public void Cancel_and_MarkPaymentFailed_enforce_PendingPayment_only_and_lock_terminal_states()
    {
        var cancelledOrder = CreateSampleOrder();
        cancelledOrder.ClearDomainEvents();
        cancelledOrder.Cancel("Changed my mind", Now.AddMinutes(2));

        Assert.Equal(OrderStatus.Cancelled, cancelledOrder.Status);
        Assert.Equal(PaymentStatus.Cancelled, cancelledOrder.PaymentStatus);
        Assert.IsType<OrderCancelledDomainEvent>(Assert.Single(cancelledOrder.DomainEvents));

        Assert.Throws<InvalidOperationException>(() => cancelledOrder.MarkAsPaid("pi_1", Now.AddMinutes(3)));
        Assert.Throws<InvalidOperationException>(() => cancelledOrder.StartProcessing(Now.AddMinutes(3)));
        Assert.Throws<InvalidOperationException>(() => cancelledOrder.MarkAsRefunded("Reason", Now.AddMinutes(3)));

        var failedOrder = CreateSampleOrder();
        failedOrder.ClearDomainEvents();
        failedOrder.MarkPaymentFailed("Card declined", Now.AddMinutes(2));

        Assert.Equal(OrderStatus.PaymentFailed, failedOrder.Status);
        Assert.Equal(PaymentStatus.Failed, failedOrder.PaymentStatus);
        Assert.IsType<OrderPaymentFailedDomainEvent>(Assert.Single(failedOrder.DomainEvents));

        Assert.Throws<InvalidOperationException>(() => failedOrder.Cancel("Late cancel", Now.AddMinutes(3)));
        Assert.Throws<InvalidOperationException>(() => failedOrder.MarkAsPaid("pi_1", Now.AddMinutes(3)));
    }

    [Fact]
    public void Invalid_state_transitions_and_payment_intent_mismatch_are_rejected()
    {
        var order = CreateSampleOrder();
        order.AttachPaymentIntent("simulated", "pi_expected", Now.AddSeconds(1));

        // Cannot skip directly to Processing / Shipped / Delivered / Refunded from PendingPayment
        Assert.Throws<InvalidOperationException>(() => order.StartProcessing(Now.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsShipped("UPS", "123", Now.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsDelivered(Now.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsRefunded("Not paid", Now.AddSeconds(2)));

        // Cannot confirm payment with mismatched PaymentIntentId
        Assert.Throws<InvalidOperationException>(() => order.MarkAsPaid("pi_wrong", Now.AddSeconds(2)));

        // Once Paid, cannot Cancel directly or re-confirm payment or skip Processing -> Delivered
        order.MarkAsPaid("pi_expected", Now.AddSeconds(3));
        Assert.Throws<InvalidOperationException>(() => order.Cancel("Too late", Now.AddSeconds(4)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsPaid("pi_expected", Now.AddSeconds(4)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsShipped("UPS", "123", Now.AddSeconds(4)));
        Assert.Throws<InvalidOperationException>(() => order.MarkAsDelivered(Now.AddSeconds(4)));
    }

    [Fact]
    public void MarkAsPaid_enforces_exact_amount_and_currency_and_AttachPaymentIntent_locks_provider()
    {
        var order = CreateSampleOrder();
        order.AttachPaymentIntent("simulated", "pi_expected", Now.AddSeconds(1));

        // Cannot overwrite PaymentProvider with a different provider
        Assert.Throws<InvalidOperationException>(() =>
            order.AttachPaymentIntent("stripe", "pi_expected", Now.AddSeconds(2)));

        // MatchesPayableAmount helper
        Assert.True(order.MatchesPayableAmount(order.TotalAmount));
        Assert.False(order.MatchesPayableAmount(Money.From(order.TotalAmount.Amount - 0.01m, Usd)));
        Assert.False(order.MatchesPayableAmount(Money.From(order.TotalAmount.Amount, Currency.From("EUR"))));

        // Underpayment or overpayment rejected by domain aggregate
        Assert.Throws<InvalidOperationException>(() =>
            order.MarkAsPaid("pi_expected", Money.From(order.TotalAmount.Amount - 1m, Usd), Now.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() =>
            order.MarkAsPaid("pi_expected", Money.From(order.TotalAmount.Amount + 1m, Usd), Now.AddSeconds(2)));

        // Currency mismatch rejected by domain aggregate
        Assert.Throws<ArgumentException>(() =>
            order.MarkAsPaid("pi_expected", Money.From(order.TotalAmount.Amount, Currency.From("EUR")), Now.AddSeconds(2)));

        // Exact amount and currency succeeds
        order.MarkAsPaid("pi_expected", order.TotalAmount, Now.AddSeconds(3));
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(PaymentStatus.Captured, order.PaymentStatus);

        // OrderNumber.Generate rejects empty entropy or default timestamp
        Assert.Throws<ArgumentException>(() => OrderNumber.Generate(Now, Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderNumber.Generate(default, Guid.NewGuid()));
    }

    [Fact]
    public void CashOnDelivery_lifecycle_keeps_payment_pending_until_delivered_cash_confirmation_and_rejects_invalid_operations()
    {
        var id = OrderId.New();
        var codOrder = Order.Create(
            id,
            OrderNumber.Generate(Now, id.Value),
            CustomerId.From("customer-cod"),
            [SampleItem(price: 50m, qty: 2)],
            SampleAddress(),
            billingAddress: null,
            ShippingSelection.Create("standard", "Standard Shipping", Money.From(9.99m, Usd)),
            Money.Zero(Usd),
            Money.From(8.00m, Usd),
            null,
            Now,
            PaymentMethod.CashOnDelivery);

        Assert.Equal(PaymentMethod.CashOnDelivery, codOrder.PaymentMethod);
        Assert.Equal(OrderStatus.PendingPayment, codOrder.Status);
        Assert.Equal(PaymentStatus.Pending, codOrder.PaymentStatus);
        Assert.Null(codOrder.PaidAt);

        // COD order cannot be marked paid via online MarkAsPaid nor confirmed before delivery
        Assert.Throws<InvalidOperationException>(() => codOrder.MarkAsPaid("pi_bad", codOrder.TotalAmount, Now.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => codOrder.ConfirmCashOnDeliveryPayment("cod-1", codOrder.TotalAmount, Now.AddMinutes(1)));

        // COD order can enter Processing, Shipped, and Delivered while PaymentStatus stays Pending
        codOrder.StartProcessing(Now.AddMinutes(2));
        Assert.Equal(OrderStatus.Processing, codOrder.Status);
        Assert.Equal(PaymentStatus.Pending, codOrder.PaymentStatus);
        Assert.Throws<InvalidOperationException>(() => codOrder.ConfirmCashOnDeliveryPayment("cod-1", codOrder.TotalAmount, Now.AddMinutes(3)));

        codOrder.MarkAsShipped("LocalCourier", "TRK-COD-1", Now.AddHours(1));
        Assert.Equal(OrderStatus.Shipped, codOrder.Status);
        Assert.Equal(PaymentStatus.Pending, codOrder.PaymentStatus);
        Assert.Throws<InvalidOperationException>(() => codOrder.ConfirmCashOnDeliveryPayment("cod-1", codOrder.TotalAmount, Now.AddHours(2)));

        codOrder.MarkAsDelivered(Now.AddDays(1));
        Assert.Equal(OrderStatus.Delivered, codOrder.Status);
        Assert.Equal(PaymentStatus.Pending, codOrder.PaymentStatus);

        // Wrong amount rejected
        Assert.Throws<InvalidOperationException>(() =>
            codOrder.ConfirmCashOnDeliveryPayment("cod-1", Money.From(codOrder.TotalAmount.Amount - 1m, Usd), Now.AddDays(1).AddMinutes(1)));

        // Confirm cash collection after delivery -> PaymentStatus becomes Captured and PaidAt is set
        codOrder.ClearDomainEvents();
        codOrder.ConfirmCashOnDeliveryPayment("cod-1", codOrder.TotalAmount, Now.AddDays(1).AddMinutes(5));
        Assert.Equal(OrderStatus.Delivered, codOrder.Status);
        Assert.Equal(PaymentStatus.Captured, codOrder.PaymentStatus);
        Assert.Equal(Now.AddDays(1).AddMinutes(5), codOrder.PaidAt);
        Assert.IsType<OrderPaidDomainEvent>(Assert.Single(codOrder.DomainEvents));

        // Duplicate cash confirmation rejected
        Assert.Throws<InvalidOperationException>(() =>
            codOrder.ConfirmCashOnDeliveryPayment("cod-1", codOrder.TotalAmount, Now.AddDays(1).AddMinutes(6)));

        // Stripe order cannot use ConfirmCashOnDeliveryPayment
        var stripeOrder = CreateSampleOrder();
        stripeOrder.MarkAsPaid("pi_stripe", stripeOrder.TotalAmount, Now.AddMinutes(1));
        stripeOrder.StartProcessing(Now.AddMinutes(2));
        stripeOrder.MarkAsShipped("UPS", "1Z1", Now.AddMinutes(3));
        stripeOrder.MarkAsDelivered(Now.AddMinutes(4));
        Assert.Throws<InvalidOperationException>(() =>
            stripeOrder.ConfirmCashOnDeliveryPayment("cod-bad", stripeOrder.TotalAmount, Now.AddMinutes(5)));
    }
}
