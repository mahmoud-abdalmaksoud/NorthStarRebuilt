using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;
using Xunit;

namespace NorthStar.Application.Orders.Tests;

public sealed class OrderLifecycleAndWebhookTests
{
    private static async Task<PlaceOrderResultDto> PlaceSampleOrderAsync(OrdersApplicationHarness harness, string customerId = "customer-1")
    {
        harness.SeedProductInCart(customerId, catalogPrice: 80m, quantity: 2, availableStock: 10);
        var result = await harness.Sender.Send(new PlaceOrderCommand(
            customerId, $"key-{Guid.NewGuid():N}", OrdersApplicationHarness.DefaultAddress(), null, "standard"));
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    [Fact]
    public async Task Customer_isolation_hides_other_customers_orders_while_admin_can_view_all()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness, "customer-1");

        var ownerView = await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", IsAdmin: false));
        Assert.True(ownerView.IsSuccess);

        var intruderView = await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-2", IsAdmin: false));
        Assert.False(intruderView.IsSuccess);
        Assert.Contains(intruderView.Errors, e => e.Kind == ErrorKind.NotFound);

        var adminView = await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "admin-1", IsAdmin: true));
        Assert.True(adminView.IsSuccess);

        var otherHistory = await harness.Sender.Send(new GetCustomerOrdersQuery("customer-2"));
        Assert.True(otherHistory.IsSuccess);
        Assert.Empty(otherHistory.Value.Items);
    }

    [Fact]
    public async Task Verified_payment_succeeded_webhook_fulfills_inventory_marks_paid_and_deduplicates_replays()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        var (payload, sig, ts) = harness.SignWebhook(
            "evt_paid_1", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, placed.Order.TotalAmount);

        var first = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(first.IsSuccess);
        Assert.True(first.Value.Processed);
        Assert.False(first.Value.Duplicate);
        Assert.Equal(1, harness.InventoryReservations.FulfillCalls);

        var updated = await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false));
        Assert.Equal(OrderStatus.Paid, updated.Value.Status);
        Assert.Equal(PaymentStatus.Captured, updated.Value.PaymentStatus);

        // Duplicate webhook with same eventId must be ignored without re-fulfilling inventory.
        var duplicate = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(duplicate.IsSuccess);
        Assert.True(duplicate.Value.Duplicate);
        Assert.Equal(1, harness.InventoryReservations.FulfillCalls);
    }

    [Fact]
    public async Task Webhook_with_invalid_or_expired_signature_is_rejected_unauthorized()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        var (payload, sig, ts) = harness.SignWebhook(
            "evt_bad_1", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId);

        var badSig = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, "deadbeef", ts));
        Assert.False(badSig.IsSuccess);
        Assert.Contains(badSig.Errors, e => e.Kind == ErrorKind.Unauthorized);

        // Advance past tolerance window (300s) -> replay rejected
        harness.Time.Advance(TimeSpan.FromMinutes(10));
        var stale = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.False(stale.IsSuccess);
        Assert.Contains(stale.Errors, e => e.Kind == ErrorKind.Unauthorized);

        var stillPending = await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false));
        Assert.Equal(OrderStatus.PendingPayment, stillPending.Value.Status);
    }

    [Fact]
    public async Task Payment_failed_webhook_marks_order_failed_and_releases_inventory_reservation()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        var (payload, sig, ts) = harness.SignWebhook(
            "evt_fail_1", PaymentWebhookEventTypes.PaymentFailed, placed.Order.Id, placed.Payment.PaymentIntentId,
            failureReason: "Insufficient funds");

        var result = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Processed);

        var order = (await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false))).Value;
        Assert.Equal(OrderStatus.PaymentFailed, order.Status);
        Assert.Equal(PaymentStatus.Failed, order.PaymentStatus);
        Assert.Equal("Insufficient funds", order.PaymentFailureReason);
        Assert.Equal(1, harness.InventoryReservations.ReleaseCalls);
    }

    [Fact]
    public async Task Late_payment_succeeded_after_order_cancellation_triggers_automatic_refund()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        var cancelled = await harness.Sender.Send(new CancelOrderCommand(placed.Order.Id, "customer-1", false, "Changed mind"));
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Value.Status);
        Assert.Equal(1, harness.InventoryReservations.ReleaseCalls);
        Assert.Equal(1, harness.PaymentGateway.CancelIntentCalls);

        // Late payment.succeeded arrives anyway -> must NOT mark Paid or oversell; triggers automatic refund.
        var (payload, sig, ts) = harness.SignWebhook(
            "evt_late_1", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, placed.Order.TotalAmount);

        var lateResult = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(lateResult.IsSuccess);
        Assert.Equal(1, harness.PaymentGateway.RefundCalls);
        Assert.Equal(0, harness.InventoryReservations.FulfillCalls);

        var order = (await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false))).Value;
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public async Task Admin_fulfillment_and_refund_workflow_enforces_valid_transitions()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        // Cannot start processing while PendingPayment
        var earlyProcess = await harness.Sender.Send(new StartOrderProcessingCommand(placed.Order.Id, "admin-1"));
        Assert.False(earlyProcess.IsSuccess);
        Assert.Contains(earlyProcess.Errors, e => e.Code == OrdersErrors.InvalidStatusTransition.Code);

        // Confirm payment via webhook
        var (payload, sig, ts) = harness.SignWebhook(
            "evt_ok_1", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, placed.Order.TotalAmount);
        Assert.True((await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts))).IsSuccess);

        // Paid -> customer can no longer cancel directly
        var lateCancel = await harness.Sender.Send(new CancelOrderCommand(placed.Order.Id, "customer-1", false, "Cancel"));
        Assert.False(lateCancel.IsSuccess);
        Assert.Contains(lateCancel.Errors, e => e.Code == OrdersErrors.InvalidStatusTransition.Code);

        // Paid -> Processing -> Shipped -> Delivered -> Refunded
        Assert.Equal(OrderStatus.Processing, (await harness.Sender.Send(new StartOrderProcessingCommand(placed.Order.Id, "admin-1"))).Value.Status);
        Assert.Equal(OrderStatus.Shipped, (await harness.Sender.Send(new ShipOrderCommand(placed.Order.Id, "FedEx", "FX-123", "admin-1"))).Value.Status);
        Assert.Equal(OrderStatus.Delivered, (await harness.Sender.Send(new DeliverOrderCommand(placed.Order.Id, "admin-1"))).Value.Status);

        var refunded = await harness.Sender.Send(new RefundOrderCommand(placed.Order.Id, "Defective zipper", "admin-1"));
        Assert.True(refunded.IsSuccess);
        Assert.Equal(OrderStatus.Refunded, refunded.Value.Status);
        Assert.Equal(PaymentStatus.Refunded, refunded.Value.PaymentStatus);
        Assert.Equal(1, harness.PaymentGateway.RefundCalls);
    }

    [Fact]
    public async Task ReservationExpiredIntegrationEvent_cancels_unpaid_order_and_cancels_payment_intent()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        await harness.Publisher.Publish(new ReservationExpiredIntegrationEvent(
            placed.Order.ReservationId!.Value,
            placed.Order.Id,
            harness.Time.GetUtcNow().UtcDateTime));

        var order = (await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false))).Value;
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(PaymentStatus.Cancelled, order.PaymentStatus);
        Assert.Equal(1, harness.PaymentGateway.CancelIntentCalls);
    }

    [Fact]
    public async Task Payment_succeeded_webhook_rejects_missing_or_mismatched_amount_and_currency()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        // Missing amount
        var (missingPayload, missingSig, missingTs) = harness.SignWebhook(
            "evt_missing_amt", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, amount: null, currency: "USD");
        var missingRes = await harness.Sender.Send(new ProcessPaymentWebhookCommand(missingPayload, missingSig, missingTs));
        Assert.False(missingRes.IsSuccess);
        Assert.Contains(missingRes.Errors, e => e.Code == OrdersErrors.PaymentAmountMismatch.Code);

        // Underpaid amount
        var (underpaidPayload, underpaidSig, underpaidTs) = harness.SignWebhook(
            "evt_underpaid", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, amount: placed.Order.TotalAmount - 1m, currency: "USD");
        var underpaidRes = await harness.Sender.Send(new ProcessPaymentWebhookCommand(underpaidPayload, underpaidSig, underpaidTs));
        Assert.False(underpaidRes.IsSuccess);
        Assert.Contains(underpaidRes.Errors, e => e.Code == OrdersErrors.PaymentAmountMismatch.Code);

        // Wrong currency
        var (wrongCurrPayload, wrongCurrSig, wrongCurrTs) = harness.SignWebhook(
            "evt_wrong_curr", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, amount: placed.Order.TotalAmount, currency: "EUR");
        var wrongCurrRes = await harness.Sender.Send(new ProcessPaymentWebhookCommand(wrongCurrPayload, wrongCurrSig, wrongCurrTs));
        Assert.False(wrongCurrRes.IsSuccess);
        Assert.Contains(wrongCurrRes.Errors, e => e.Code == OrdersErrors.PaymentAmountMismatch.Code);

        Assert.Equal(0, harness.InventoryReservations.FulfillCalls);
        var order = (await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false))).Value;
        Assert.Equal(OrderStatus.PendingPayment, order.Status);
    }

    [Fact]
    public async Task Concurrent_webhook_PK_collision_at_commit_returns_idempotent_duplicate()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);
        harness.ProcessedEvents.SimulateConcurrentInsertOnNextStageCommit = true;

        var (payload, sig, ts) = harness.SignWebhook(
            "evt_race_1", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, placed.Order.TotalAmount);

        var result = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Duplicate);
        Assert.False(result.Value.Processed);
    }

    [Fact]
    public async Task Payment_succeeded_concurrent_cancellation_race_after_inventory_fulfill_triggers_automatic_refund()
    {
        await using var harness = new OrdersApplicationHarness();
        var placed = await PlaceSampleOrderAsync(harness);

        // Simulate concurrent order cancellation occurring right after inventory reservation is fulfilled
        // and before MarkAsPaid acquires the order for update.
        harness.InventoryReservations.OnAfterFulfill = _ =>
        {
            var concurrentOrder = harness.OrdersStore.Orders[placed.Order.Id];
            concurrentOrder.Cancel("Cancelled concurrently by customer.", harness.Time.GetUtcNow().UtcDateTime);
        };

        var (payload, sig, ts) = harness.SignWebhook(
            "evt_race_cancel", PaymentWebhookEventTypes.PaymentSucceeded, placed.Order.Id, placed.Payment.PaymentIntentId, placed.Order.TotalAmount);

        var result = await harness.Sender.Send(new ProcessPaymentWebhookCommand(payload, sig, ts));
        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Processed);
        Assert.Equal(1, harness.PaymentGateway.RefundCalls);

        var order = (await harness.Sender.Send(new GetOrderByIdQuery(placed.Order.Id, "customer-1", false))).Value;
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }
}
