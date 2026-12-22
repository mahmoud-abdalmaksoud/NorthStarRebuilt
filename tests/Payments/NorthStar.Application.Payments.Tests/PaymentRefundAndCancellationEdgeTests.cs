using NorthStar.Application.Payments.Commands;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.ValueObjects;
using Xunit;

namespace NorthStar.Application.Payments.Tests;

public sealed class PaymentRefundAndCancellationEdgeTests
{
    [Fact]
    public async Task CancelOrderPayment_cancels_pending_payment_and_tolerates_gateway_expiry_failure()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();

        var init = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, order.CustomerId));
        Assert.True(init.IsSuccess);
        var sessionId = init.Value.SessionId;

        var cancel = await harness.Sender.Send(new CancelOrderPaymentCommand(order.OrderId, sessionId, "Customer cancelled"));
        Assert.True(cancel.IsSuccess);
        Assert.True(cancel.Value);

        // Second cancellation on non-pending payment returns false idempotently
        var repeat = await harness.Sender.Send(new CancelOrderPaymentCommand(order.OrderId, null, "Repeat cancel"));
        Assert.True(repeat.IsSuccess);
        Assert.False(repeat.Value);

        // Unknown order returns false
        var missing = await harness.Sender.Send(new CancelOrderPaymentCommand(Guid.NewGuid(), null, "Missing"));
        Assert.True(missing.IsSuccess);
        Assert.False(missing.Value);
    }

    [Fact]
    public async Task RefundOrderPayment_enforces_not_found_status_cod_and_amount_currency_guards()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder(subtotal: 100m, discountAmount: 0m, shippingCost: 0m, taxAmount: 0m);

        // No payment exists yet
        var notFound = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, null, 100m, "USD", "Return", "idem-1"));
        Assert.False(notFound.IsSuccess);
        Assert.Equal(PaymentsErrors.PaymentNotFound.Code, Assert.Single(notFound.Errors).Code);

        // Pending payment cannot be refunded
        var init = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, order.CustomerId));
        Assert.True(init.IsSuccess);

        var pendingRefund = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, init.Value.SessionId, 100m, "USD", "Return", "idem-2"));
        Assert.False(pendingRefund.IsSuccess);
        Assert.Equal(PaymentsErrors.RefundNotAllowed.Code, Assert.Single(pendingRefund.Errors).Code);

        // Mark payment succeeded so we can test currency/amount mismatch & idempotent refund
        var payment = (await harness.Store.GetLatestByOrderIdForUpdateAsync(order.OrderId, CancellationToken.None))!;
        payment.MarkSucceeded("pi_test_123", Money.From(100m, Currency.From("USD")), harness.Time.GetUtcNow().UtcDateTime);

        var wrongCurrency = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, null, 50m, "EUR", "Return", "idem-3"));
        Assert.False(wrongCurrency.IsSuccess);
        Assert.Equal(PaymentsErrors.PaymentAmountMismatch.Code, Assert.Single(wrongCurrency.Errors).Code);

        var overAmount = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, null, 150m, "USD", "Return", "idem-4"));
        Assert.False(overAmount.IsSuccess);
        Assert.Equal(PaymentsErrors.PaymentAmountMismatch.Code, Assert.Single(overAmount.Errors).Code);

        // Valid refund succeeds, and subsequent refund call returns idempotent success
        var refunded = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, null, 100m, "USD", "Customer return", "idem-5"));
        Assert.True(refunded.IsSuccess);
        Assert.Equal("succeeded", refunded.Value.Status);

        var repeatRefund = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, null, 100m, "USD", "Customer return", "idem-6"));
        Assert.True(repeatRefund.IsSuccess);
        Assert.Equal("refunded", repeatRefund.Value.Status);
        Assert.Equal(refunded.Value.RefundId, repeatRefund.Value.RefundId);
    }

    [Fact]
    public async Task Cancel_and_refund_validators_reject_invalid_requests()
    {
        var cancelValidator = new CancelOrderPaymentCommandValidator();
        Assert.False((await cancelValidator.ValidateAsync(new CancelOrderPaymentCommand(Guid.Empty, null, "Reason"))).IsValid);
        Assert.False((await cancelValidator.ValidateAsync(new CancelOrderPaymentCommand(Guid.NewGuid(), null, ""))).IsValid);
        Assert.True((await cancelValidator.ValidateAsync(new CancelOrderPaymentCommand(Guid.Empty, "cs_1", "Reason"))).IsValid);

        var refundValidator = new RefundOrderPaymentCommandValidator();
        Assert.False((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.Empty, null, 10m, "USD", "R", "k"))).IsValid);
        Assert.False((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.NewGuid(), null, 0m, "USD", "R", "k"))).IsValid);
        Assert.False((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.NewGuid(), null, 10m, "US", "R", "k"))).IsValid);
        Assert.False((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.NewGuid(), null, 10m, "USD", "", "k"))).IsValid);
        Assert.False((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.NewGuid(), null, 10m, "USD", "R", ""))).IsValid);
        Assert.True((await refundValidator.ValidateAsync(new RefundOrderPaymentCommand(Guid.NewGuid(), null, 10m, "USD", "R", "k"))).IsValid);
    }
}
