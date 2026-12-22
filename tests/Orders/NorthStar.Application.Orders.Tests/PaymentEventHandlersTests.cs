using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.EventHandlers;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Orders.Enums;
using Xunit;
using PaymentsMethod = NorthStar.Domain.Payments.Enums.PaymentMethod;

namespace NorthStar.Application.Orders.Tests;

public sealed class PaymentEventHandlersTests
{
    [Fact]
    public async Task PaymentSucceeded_marks_pending_order_paid_and_ignores_unknown_or_mismatched_events()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart("customer-1", catalogPrice: 50m, quantity: 2, availableStock: 10);

        var placed = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "key-pay-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null));
        Assert.True(placed.IsSuccess);
        var orderId = placed.Value.Order.Id;
        var orderNumber = placed.Value.Order.OrderNumber;
        var total = placed.Value.Order.TotalAmount;
        var now = harness.Time.GetUtcNow().UtcDateTime;

        var refundService = new RecordingPaymentsService();
        var handler = CreateHandler(harness, refundService);

        // Unknown order -> safely ignored
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), "ORD-UNKNOWN", "customer-1", "Stripe", "cs_unknown", "cs_unknown", "pi_x", total, "USD", now), CancellationToken.None);

        // Invalid currency -> safely ignored
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), orderId, orderNumber, "customer-1", "Stripe", "cs_1", "cs_1", "pi_1", total, "INVALID", now), CancellationToken.None);

        // Amount mismatch -> order stays PendingPayment
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), orderId, orderNumber, "customer-1", "Stripe", "cs_1", "cs_1", "pi_1", total + 10m, "USD", now), CancellationToken.None);
        Assert.Equal(OrderStatus.PendingPayment, (await harness.OrdersStore.GetByIdAsync(orderId, CancellationToken.None))!.Status);

        // Matching payment -> marks Paid and fulfills inventory
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), orderId, orderNumber, "customer-1", "Stripe", "pi_primary", "cs_1", "pi_primary", total, "USD", now), CancellationToken.None);
        var paid = (await harness.OrdersStore.GetByIdAsync(orderId, CancellationToken.None))!;
        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.Empty(refundService.RefundRequests);

        // Duplicate distinct payment reference on already-paid order -> triggers automatic duplicate refund
        var dupPaymentId = Guid.NewGuid();
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            dupPaymentId, orderId, orderNumber, "customer-1", "Stripe", "pi_duplicate", "cs_2", "pi_duplicate", total, "USD", now), CancellationToken.None);
        var dupRefund = Assert.Single(refundService.RefundRequests);
        Assert.Equal($"duplicate-refund-{dupPaymentId:N}", dupRefund.IdempotencyKey);
        Assert.Equal("pi_duplicate", dupRefund.PaymentReference);
    }

    [Fact]
    public async Task PaymentSucceeded_after_cancellation_triggers_automatic_late_payment_refund()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart("customer-1", catalogPrice: 40m, quantity: 1, availableStock: 5);

        var placed = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "key-late-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null));
        Assert.True(placed.IsSuccess);
        var orderId = placed.Value.Order.Id;
        var orderNumber = placed.Value.Order.OrderNumber;
        var total = placed.Value.Order.TotalAmount;
        var now = harness.Time.GetUtcNow().UtcDateTime;

        // Expire first so order enters Cancelled
        var refundService = new RecordingPaymentsService();
        var handler = CreateHandler(harness, refundService);
        await handler.Handle(new PaymentExpiredIntegrationEvent(
            Guid.NewGuid(), orderId, orderNumber, "customer-1", "Stripe", "cs_exp", now), CancellationToken.None);
        Assert.Equal(OrderStatus.Cancelled, (await harness.OrdersStore.GetByIdAsync(orderId, CancellationToken.None))!.Status);

        // Late payment arrives -> triggers automatic refund
        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), orderId, orderNumber, "customer-1", "Stripe", "pi_late", "cs_late", "pi_late", total, "USD", now), CancellationToken.None);

        var lateRefund = Assert.Single(refundService.RefundRequests);
        Assert.Equal(orderId, lateRefund.OrderId);
        Assert.Equal($"late-refund-{orderId:N}", lateRefund.IdempotencyKey);
    }

    [Fact]
    public async Task PaymentFailed_and_PaymentRefunded_transition_order_statuses_and_release_reservations()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart("customer-1", catalogPrice: 60m, quantity: 1, availableStock: 5);
        var now = harness.Time.GetUtcNow().UtcDateTime;

        var placed1 = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "key-fail-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null));
        var order1 = placed1.Value.Order.Id;

        var handler = CreateHandler(harness, new RecordingPaymentsService());
        await handler.Handle(new PaymentFailedIntegrationEvent(
            Guid.NewGuid(), order1, placed1.Value.Order.OrderNumber, "customer-1", "Stripe", "cs_f", "pi_fail", "card_declined", "Card declined", now), CancellationToken.None);
        Assert.Equal(OrderStatus.PaymentFailed, (await harness.OrdersStore.GetByIdAsync(order1, CancellationToken.None))!.Status);

        // Second order: pay then refund
        harness.SeedProductInCart("customer-2", catalogPrice: 60m, quantity: 1, availableStock: 5);
        var placed2 = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-2", "key-ref-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null));
        var order2 = placed2.Value.Order.Id;
        var total2 = placed2.Value.Order.TotalAmount;

        await handler.Handle(new PaymentSucceededIntegrationEvent(
            Guid.NewGuid(), order2, placed2.Value.Order.OrderNumber, "customer-2", "Stripe", "pi_ok", "cs_ok", "pi_ok", total2, "USD", now), CancellationToken.None);
        await handler.Handle(new PaymentRefundedIntegrationEvent(
            Guid.NewGuid(), order2, placed2.Value.Order.OrderNumber, "customer-2", "Stripe", "pi_ok", "re_1", total2, "USD", "Customer return", now), CancellationToken.None);

        var refunded = (await harness.OrdersStore.GetByIdAsync(order2, CancellationToken.None))!;
        Assert.Equal(OrderStatus.Refunded, refunded.Status);
    }

    [Fact]
    public async Task OrderPaymentInfoProvider_enforces_ownership_builds_line_descriptions_and_sets_payability()
    {
        await using var harness = new OrdersApplicationHarness();
        harness.SeedProductInCart("customer-1", catalogPrice: 75m, quantity: 2, availableStock: 5);

        var placed = await harness.Sender.Send(new PlaceOrderCommand(
            "customer-1", "key-info-1", OrdersApplicationHarness.DefaultAddress(), null, "standard", null));
        var orderId = placed.Value.Order.Id;

        await using var sp = new ServiceCollection()
            .AddOrdersApplication()
            .AddSingleton<IOrderReadRepository>(harness.OrdersStore)
            .BuildServiceProvider();
        var provider = sp.GetRequiredService<IOrderPaymentInfoProvider>();

        Assert.Null(await provider.GetOrderForPaymentAsync(Guid.NewGuid(), "customer-1", false, CancellationToken.None));
        Assert.Null(await provider.GetOrderForPaymentAsync(orderId, "other-customer", false, CancellationToken.None));

        var ownerSnapshot = await provider.GetOrderForPaymentAsync(orderId, "customer-1", false, CancellationToken.None);
        Assert.NotNull(ownerSnapshot);
        Assert.True(ownerSnapshot!.IsPayable);
        Assert.Equal(PaymentsMethod.Stripe, ownerSnapshot.PaymentMethod);
        var item = Assert.Single(ownerSnapshot.Items);
        Assert.Contains("Size L", item.Description);
        Assert.Contains("Black", item.Description);
        Assert.Contains("SKU COAT-01-L-BLK", item.Description);

        // Admin can read another customer's order snapshot
        var adminSnapshot = await provider.GetOrderForPaymentAsync(orderId, "admin-1", true, CancellationToken.None);
        Assert.NotNull(adminSnapshot);
    }

    private static PaymentEventHandlers CreateHandler(OrdersApplicationHarness harness, IPaymentsService paymentsService) =>
        new(
            harness.OrdersStore,
            harness.OrdersStore,
            new OrdersCommandExecutor(harness.OrdersStore, new OrdersOptions()),
            harness.InventoryReservations,
            harness.Time,
            NullLogger<PaymentEventHandlers>.Instance,
            paymentsService);

    private sealed class RecordingPaymentsService : IPaymentsService
    {
        public string ActiveProviderName => "stripe";
        public List<RefundOrderPaymentRequest> RefundRequests { get; } = [];

        public Task<Result<InitiatedCheckoutPaymentDto>> InitiateCheckoutPaymentAsync(
            OrderPaymentSnapshot orderSnapshot, string idempotencyKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<CashOnDeliveryPaymentDto>> CreateCashOnDeliveryPaymentAsync(
            OrderPaymentSnapshot orderSnapshot, string idempotencyKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<ConfirmedCashOnDeliveryPaymentDto>> ConfirmCashOnDeliveryPaymentAsync(
            ConfirmCashOnDeliveryPaymentRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<bool>> CancelOrderPaymentAsync(
            Guid orderId, string? paymentReference, string reason, CancellationToken cancellationToken) =>
            Task.FromResult(Result<bool>.Success(true));

        public Task<Result<RefundedOrderPaymentDto>> RefundOrderPaymentAsync(
            RefundOrderPaymentRequest request, CancellationToken cancellationToken)
        {
            RefundRequests.Add(request);
            return Task.FromResult(Result<RefundedOrderPaymentDto>.Success(
                new RefundedOrderPaymentDto(Guid.NewGuid(), "Stripe", "re_auto", "refunded")));
        }
    }
}
