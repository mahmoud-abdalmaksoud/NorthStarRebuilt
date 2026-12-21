using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Commands;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments.Enums;
using Xunit;

namespace NorthStar.Application.Payments.Tests;

public sealed class StripeWebhookHandlingTests
{
    [Fact]
    public async Task Invalid_webhook_signature_is_rejected_before_touching_payments()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));

        var result = await harness.Sender.Send(new ProcessStripeWebhookCommand("{\"id\":\"evt_bad\"}", "t=1,v1=invalid"));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == PaymentsErrors.InvalidWebhookSignature.Code);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(harness.Store.AllPayments).Status);
        Assert.Equal(0, harness.OutboxTrigger.FlushCalls);
    }

    [Fact]
    public async Task Checkout_session_completed_paid_confirms_payment_flushes_outbox_and_deduplicates_replays()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_cs_paid_1", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_test_paid_1", null,
            SessionPaymentStatus: "paid", Amount: order.TotalAmount, Currency: order.Currency,
            FailureCode: null, FailureReason: null, OccurredAtUtc: harness.Time.GetUtcNow().UtcDateTime));

        var first = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(first.IsSuccess);
        Assert.True(first.Value.Processed);
        Assert.False(first.Value.Duplicate);
        Assert.Equal(1, harness.OutboxTrigger.FlushCalls);

        var payment = Assert.Single(harness.Store.AllPayments);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal("pi_test_paid_1", payment.ExternalPaymentIntentId);

        // Duplicate delivery with same Stripe Event ID must be ignored idempotently
        var replay = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(replay.IsSuccess);
        Assert.True(replay.Value.Duplicate);
        Assert.False(replay.Value.Processed);
        Assert.Equal(1, harness.OutboxTrigger.FlushCalls);
    }

    [Fact]
    public async Task Checkout_session_completed_unpaid_moves_to_processing_and_waits_for_async_webhook()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        // 1. checkout.session.completed with payment_status = "unpaid" (delayed payment method)
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_async_1", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_async_1", null,
            SessionPaymentStatus: "unpaid", Amount: order.TotalAmount, Currency: order.Currency,
            null, null, harness.Time.GetUtcNow().UtcDateTime));

        var pendingAsync = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(pendingAsync.IsSuccess);
        Assert.Equal(PaymentStatus.Processing, Assert.Single(harness.Store.AllPayments).Status);

        // 2. checkout.session.async_payment_succeeded settles payment
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_async_2", "checkout.session.async_payment_succeeded", WebhookEventKind.CheckoutSessionAsyncPaymentSucceeded,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_async_1", null,
            SessionPaymentStatus: "paid", Amount: order.TotalAmount, Currency: order.Currency,
            null, null, harness.Time.GetUtcNow().UtcDateTime));

        var settled = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(settled.IsSuccess);
        Assert.True(settled.Value.Processed);
        Assert.Equal(PaymentStatus.Succeeded, Assert.Single(harness.Store.AllPayments).Status);
    }

    [Fact]
    public async Task Checkout_session_completed_rejects_mismatched_amount_and_does_not_mark_paid()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_tampered", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_tampered", null,
            SessionPaymentStatus: "paid", Amount: 1.00m, Currency: order.Currency,
            null, null, harness.Time.GetUtcNow().UtcDateTime));

        var result = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == PaymentsErrors.PaymentAmountMismatch.Code);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(harness.Store.AllPayments).Status);
    }

    [Fact]
    public async Task Card_decline_during_open_checkout_session_records_attempt_then_allows_retry_or_expiry()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        // Card declined while session is still open -> records failure telemetry, keeps session open for retry
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_pi_fail_1", "payment_intent.payment_failed", WebhookEventKind.PaymentIntentPaymentFailed,
            initiated.PaymentId, order.OrderId, null, "pi_decline_1", null,
            null, order.TotalAmount, order.Currency,
            FailureCode: "insufficient_funds", FailureReason: "Your card has insufficient funds.",
            OccurredAtUtc: harness.Time.GetUtcNow().UtcDateTime));

        var declineRes = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(declineRes.IsSuccess);
        var payment = Assert.Single(harness.Store.AllPayments);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(1, payment.FailureCount);
        Assert.Equal("insufficient_funds", payment.FailureCode);

        // Session later expires -> marks payment Expired and triggers outbox
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_cs_exp_1", "checkout.session.expired", WebhookEventKind.CheckoutSessionExpired,
            initiated.PaymentId, order.OrderId, initiated.SessionId, null, null,
            "unpaid", order.TotalAmount, order.Currency, null, null, harness.Time.GetUtcNow().UtcDateTime));

        var expiredRes = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(expiredRes.IsSuccess);
        Assert.True(expiredRes.Value.Processed);
        Assert.Equal(PaymentStatus.Expired, payment.Status);
    }

    [Fact]
    public async Task Async_payment_failed_and_expired_session_pi_failure_mark_payment_failed()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_async_fail_1", "checkout.session.async_payment_failed", WebhookEventKind.CheckoutSessionAsyncPaymentFailed,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_async_fail", null,
            "unpaid", order.TotalAmount, order.Currency, "bank_declined", "ACH debit returned", harness.Time.GetUtcNow().UtcDateTime));

        var res = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(res.IsSuccess);
        Assert.True(res.Value.Processed);
        Assert.Equal(PaymentStatus.Failed, Assert.Single(harness.Store.AllPayments).Status);
    }

    [Fact]
    public async Task Out_of_order_failure_or_expiration_after_success_is_safely_ignored()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        // First: succeeded
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_ok_1", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_ok_1", null,
            "paid", order.TotalAmount, order.Currency, null, null, harness.Time.GetUtcNow().UtcDateTime));
        Assert.True((await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"))).IsSuccess);

        // Second (out-of-order): late payment_intent.payment_failed & checkout.session.expired
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_late_fail", "payment_intent.payment_failed", WebhookEventKind.PaymentIntentPaymentFailed,
            initiated.PaymentId, order.OrderId, null, "pi_ok_1", null,
            null, order.TotalAmount, order.Currency, "card_declined", "Late decline", harness.Time.GetUtcNow().UtcDateTime));
        var lateFail = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(lateFail.IsSuccess);
        Assert.False(lateFail.Value.Processed);

        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_late_exp", "checkout.session.expired", WebhookEventKind.CheckoutSessionExpired,
            initiated.PaymentId, order.OrderId, initiated.SessionId, null, null,
            "unpaid", order.TotalAmount, order.Currency, null, null, harness.Time.GetUtcNow().UtcDateTime));
        var lateExp = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(lateExp.IsSuccess);
        Assert.False(lateExp.Value.Processed);

        Assert.Equal(PaymentStatus.Succeeded, Assert.Single(harness.Store.AllPayments).Status);
    }

    [Fact]
    public async Task Concurrent_duplicate_webhook_commit_collision_resolves_as_idempotent_duplicate()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;
        harness.Store.FailNextCommitWithDuplicateEvent = true;

        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_race_1", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            initiated.PaymentId, order.OrderId, initiated.SessionId, "pi_race_1", null,
            "paid", order.TotalAmount, order.Currency, null, null, harness.Time.GetUtcNow().UtcDateTime));

        var raceResult = await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"));
        Assert.True(raceResult.IsSuccess);
        Assert.True(raceResult.Value.Duplicate);
        Assert.False(raceResult.Value.Processed);
    }

    [Fact]
    public async Task Cancel_expires_open_session_and_refund_calls_gateway_and_marks_refunded()
    {
        await using var harness = new PaymentsApplicationHarness();

        // Cancel flow
        var order1 = harness.SeedOrder();
        var init1 = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order1.OrderId, "customer-1"))).Value;
        var cancelRes = await harness.PaymentsService.CancelOrderPaymentAsync(order1.OrderId, init1.SessionId, "Order cancelled", CancellationToken.None);
        Assert.True(cancelRes.IsSuccess);
        Assert.True(cancelRes.Value);
        Assert.Equal(1, harness.Gateway.ExpireSessionCalls);
        Assert.Equal(PaymentStatus.Cancelled, harness.Store.AllPayments.Single(p => p.OrderId == order1.OrderId).Status);

        // Refund flow
        var order2 = harness.SeedOrder();
        var init2 = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order2.OrderId, "customer-1"))).Value;
        harness.Gateway.WebhookVerifier = (_, _) => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            "stripe", "evt_paid_for_refund", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            init2.PaymentId, order2.OrderId, init2.SessionId, "pi_for_refund", null,
            "paid", order2.TotalAmount, order2.Currency, null, null, harness.Time.GetUtcNow().UtcDateTime));
        Assert.True((await harness.Sender.Send(new ProcessStripeWebhookCommand("{}", "sig"))).IsSuccess);

        var refundRes = await harness.PaymentsService.RefundOrderPaymentAsync(
            new RefundOrderPaymentRequest(order2.OrderId, init2.SessionId, order2.TotalAmount, order2.Currency, "Return", "refund-idem-1"),
            CancellationToken.None);
        Assert.True(refundRes.IsSuccess);
        Assert.Equal(1, harness.Gateway.RefundCalls);
        Assert.Equal(PaymentStatus.Refunded, harness.Store.AllPayments.Single(p => p.OrderId == order2.OrderId).Status);
    }
}
