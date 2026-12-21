using NorthStar.Application.Payments.Commands;
using NorthStar.Application.Payments.Queries;
using NorthStar.Domain.Payments.Enums;
using Xunit;

namespace NorthStar.Application.Payments.Tests;

public sealed class PaymentInitiationAndQueryTests
{
    [Fact]
    public async Task InitiateCheckoutPayment_uses_trusted_server_side_order_total_and_reuses_active_session_idempotently()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder(subtotal: 160m, discountAmount: 16m, shippingCost: 0m, taxAmount: 11.52m);

        var first = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));
        Assert.True(first.IsSuccess);
        Assert.Equal("stripe", first.Value.Provider);
        Assert.Equal(155.52m, first.Value.Amount);
        Assert.Equal("USD", first.Value.Currency);
        Assert.StartsWith("https://checkout.stripe.com/c/pay/cs_test_", first.Value.CheckoutUrl);
        Assert.Equal(1, harness.Gateway.CreateSessionCalls);

        // Discounted order sends single authoritative summary line matching exact total (no negative line item)
        var lineItem = Assert.Single(harness.Gateway.LastCreateRequest!.LineItems);
        Assert.Equal(155.52m, lineItem.UnitAmount.Amount);
        Assert.Equal(1, lineItem.Quantity);

        // Repeating initiation while session is still active returns the same session without calling Stripe again
        var second = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.SessionId, second.Value.SessionId);
        Assert.Equal(first.Value.CheckoutUrl, second.Value.CheckoutUrl);
        Assert.Equal(1, harness.Gateway.CreateSessionCalls);
    }

    [Fact]
    public async Task InitiateCheckoutPayment_builds_itemized_lines_when_no_discount_and_matches_exact_total()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder(subtotal: 160m, discountAmount: 0m, shippingCost: 9.99m, taxAmount: 12.80m);

        var result = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));
        Assert.True(result.IsSuccess);

        var lines = harness.Gateway.LastCreateRequest!.LineItems;
        Assert.Equal(3, lines.Count); // Product + Shipping + Tax
        Assert.Equal(182.79m, lines.Sum(l => l.UnitAmount.Amount * l.Quantity));
    }

    [Fact]
    public async Task InitiateCheckoutPayment_rejects_missing_order_other_customer_and_non_payable_order()
    {
        await using var harness = new PaymentsApplicationHarness();
        var nonPayable = harness.SeedOrder(customerId: "customer-1", isPayable: false);
        var payable = harness.SeedOrder(customerId: "customer-1", isPayable: true);

        var missing = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(Guid.NewGuid(), "customer-1"));
        Assert.False(missing.IsSuccess);
        Assert.Contains(missing.Errors, e => e.Code == PaymentsErrors.OrderNotFound.Code);

        var intruder = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(payable.OrderId, "customer-2"));
        Assert.False(intruder.IsSuccess);
        Assert.Contains(intruder.Errors, e => e.Code == PaymentsErrors.OrderNotFound.Code);

        var notPayableRes = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(nonPayable.OrderId, "customer-1"));
        Assert.False(notPayableRes.IsSuccess);
        Assert.Contains(notPayableRes.Errors, e => e.Code == PaymentsErrors.OrderNotPayable.Code);
        Assert.Equal(0, harness.Gateway.CreateSessionCalls);
    }

    [Fact]
    public async Task Gateway_error_or_network_exception_marks_local_payment_failed_and_returns_unavailable()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder();
        harness.Gateway.NextCreateSessionException = new HttpRequestException("Stripe network timeout");

        var result = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Kind == ErrorKind.Unavailable);

        var payment = Assert.Single(harness.Store.AllPayments);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Equal("session_creation_failed", payment.FailureCode);
    }

    [Fact]
    public async Task Session_status_query_is_read_only_and_enforces_customer_isolation()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder(customerId: "customer-1");
        var initiated = (await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"))).Value;

        var status = await harness.Sender.Send(new GetCheckoutSessionStatusQuery(initiated.SessionId, "customer-1"));
        Assert.True(status.IsSuccess);
        Assert.Equal(PaymentStatus.Pending, status.Value.Status);
        Assert.False(status.Value.IsConfirmedByWebhook);

        var intruder = await harness.Sender.Send(new GetCheckoutSessionStatusQuery(initiated.SessionId, "customer-2"));
        Assert.False(intruder.IsSuccess);
        Assert.Contains(intruder.Errors, e => e.Kind == ErrorKind.NotFound);

        var admin = await harness.Sender.Send(new GetPaymentByOrderIdQuery(order.OrderId, "admin-1", IsAdmin: true));
        Assert.True(admin.IsSuccess);
        Assert.Equal(initiated.PaymentId, admin.Value.Id);
    }

    [Fact]
    public async Task CashOnDelivery_payment_creation_confirmation_and_Stripe_isolation_work_correctly()
    {
        await using var harness = new PaymentsApplicationHarness();
        var order = harness.SeedOrder(subtotal: 100m, discountAmount: 0m, shippingCost: 0m, taxAmount: 8m);
        var codSnapshot = order with { PaymentMethod = PaymentMethod.CashOnDelivery };

        // 1. Create COD payment locally without calling Stripe gateway
        var created = await harness.Sender.Send(new CreateCashOnDeliveryPaymentCommand(codSnapshot, "idem-cod-1"));
        Assert.True(created.IsSuccess);
        Assert.Equal(PaymentMethod.CashOnDelivery, created.Value.PaymentMethod);
        Assert.Equal("cash_on_delivery", created.Value.Provider);
        Assert.Equal("pending", created.Value.Status);
        Assert.Equal(0, harness.Gateway.CreateSessionCalls);

        // 2. COD order must NEVER enter Stripe checkout session creation
        var stripeAttempt = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(order.OrderId, "customer-1"));
        Assert.False(stripeAttempt.IsSuccess);
        Assert.Contains(stripeAttempt.Errors, e => e.Code == PaymentsErrors.CodStripeNotAllowed.Code);
        Assert.Equal(0, harness.Gateway.CreateSessionCalls);

        // 3. Confirm COD cash collection succeeds and transitions Payment -> Succeeded
        var confirmed = await harness.Sender.Send(new ConfirmCashOnDeliveryPaymentCommand(
            order.OrderId, 108m, "USD", "staff-1", "Collected by courier"));
        Assert.True(confirmed.IsSuccess);
        Assert.Equal("succeeded", confirmed.Value.Status);
        Assert.Equal(PaymentMethod.CashOnDelivery, confirmed.Value.PaymentMethod);

        // 4. Duplicate cash collection confirmation is rejected
        var duplicate = await harness.Sender.Send(new ConfirmCashOnDeliveryPaymentCommand(
            order.OrderId, 108m, "USD", "staff-1", "Duplicate click"));
        Assert.False(duplicate.IsSuccess);
        Assert.Contains(duplicate.Errors, e => e.Code == PaymentsErrors.PaymentAlreadyConfirmed.Code);

        // 5. Stripe online refund API cannot be invoked on COD payments
        var refundAttempt = await harness.Sender.Send(new RefundOrderPaymentCommand(
            order.OrderId, confirmed.Value.PaymentReference, 108m, "USD", "Return", "ref-cod-1"));
        Assert.False(refundAttempt.IsSuccess);
        Assert.Contains(refundAttempt.Errors, e => e.Code == PaymentsErrors.RefundNotAllowed.Code);
    }

    [Fact]
    public async Task ConfirmCashOnDeliveryPayment_rejects_Stripe_and_cancelled_COD_payments()
    {
        await using var harness = new PaymentsApplicationHarness();
        var stripeOrder = harness.SeedOrder(subtotal: 80m, discountAmount: 0m, shippingCost: 0m, taxAmount: 6.40m);
        var initiatedStripe = await harness.Sender.Send(new InitiateCheckoutPaymentForOrderCommand(stripeOrder.OrderId, "customer-1"));
        Assert.True(initiatedStripe.IsSuccess);

        var codConfirmOnStripe = await harness.Sender.Send(new ConfirmCashOnDeliveryPaymentCommand(
            stripeOrder.OrderId, 86.40m, "USD", "staff-1"));
        Assert.False(codConfirmOnStripe.IsSuccess);
        Assert.Contains(codConfirmOnStripe.Errors, e => e.Code == PaymentsErrors.CodPaymentRequired.Code);

        var codOrder = harness.SeedOrder(subtotal: 50m, discountAmount: 0m, shippingCost: 0m, taxAmount: 4m);
        var codCreated = await harness.Sender.Send(new CreateCashOnDeliveryPaymentCommand(
            codOrder with { PaymentMethod = PaymentMethod.CashOnDelivery }, "idem-cod-cancel"));
        Assert.True(codCreated.IsSuccess);

        var cancelled = await harness.Sender.Send(new CancelOrderPaymentCommand(codOrder.OrderId, codCreated.Value.PaymentReference, "Cancelled before delivery"));
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(0, harness.Gateway.ExpireSessionCalls);

        var confirmAfterCancel = await harness.Sender.Send(new ConfirmCashOnDeliveryPaymentCommand(
            codOrder.OrderId, 54m, "USD", "staff-1"));
        Assert.False(confirmAfterCancel.IsSuccess);
        Assert.Contains(confirmAfterCancel.Errors, e => e.Code == PaymentsErrors.InvalidStatusTransition.Code);
    }
}
