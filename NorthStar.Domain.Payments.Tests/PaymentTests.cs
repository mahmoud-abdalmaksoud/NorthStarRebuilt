using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.Events;
using NorthStar.Domain.Payments.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Payments.Tests;

public sealed class PaymentTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Payment CreateSamplePayment(decimal amount = 155.52m, string currency = "USD") =>
        Payment.Create(
            PaymentId.New(),
            Guid.NewGuid(),
            "ORD-20261202-ABCD",
            "customer-1",
            "Stripe",
            Money.From(amount, Currency.From(currency)),
            Now);

    [Fact]
    public void Create_initializes_pending_payment_and_raises_initiated_event()
    {
        var payment = CreateSamplePayment();

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal("stripe", payment.Provider);
        Assert.Equal(155.52m, payment.Amount.Amount);
        Assert.Equal("USD", payment.Currency.Code);
        Assert.Single(payment.DomainEvents);
        Assert.IsType<PaymentInitiatedDomainEvent>(payment.DomainEvents[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Create_rejects_non_positive_amounts(decimal invalidAmount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Payment.Create(PaymentId.New(), Guid.NewGuid(), "ORD-1", "customer-1", "stripe",
                Money.From(Math.Max(0m, invalidAmount), Currency.Usd), Now));
    }

    [Fact]
    public void AttachCheckoutSession_populates_session_url_and_reports_active_until_expiry()
    {
        var payment = CreateSamplePayment();
        var expiresAt = Now.AddMinutes(30);

        payment.AttachCheckoutSession("cs_test_123", "https://checkout.stripe.com/c/pay/cs_test_123", expiresAt, null, Now.AddSeconds(1));

        Assert.Equal("cs_test_123", payment.ExternalSessionId);
        Assert.Equal("https://checkout.stripe.com/c/pay/cs_test_123", payment.CheckoutUrl);
        Assert.Equal("cs_test_123", payment.PaymentReference);
        Assert.True(payment.IsSessionActive(Now.AddMinutes(10)));
        Assert.False(payment.IsSessionActive(Now.AddMinutes(31)));

        // Rejects attaching a conflicting session ID
        Assert.Throws<InvalidOperationException>(() =>
            payment.AttachCheckoutSession("cs_test_other", "https://checkout.stripe.com/c/pay/cs_test_other", expiresAt, null, Now.AddSeconds(2)));
    }

    [Fact]
    public void MarkSucceeded_transitions_from_pending_and_is_idempotent()
    {
        var payment = CreateSamplePayment();
        payment.AttachCheckoutSession("cs_test_123", "https://checkout.stripe.com/c/pay/cs_test_123", Now.AddMinutes(30), null, Now.AddSeconds(1));
        payment.ClearDomainEvents();

        var transitioned = payment.MarkSucceeded("pi_test_999", Money.From(155.52m, Currency.Usd), Now.AddMinutes(2));

        Assert.True(transitioned);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal("pi_test_999", payment.ExternalPaymentIntentId);
        Assert.Equal(Now.AddMinutes(2), payment.CompletedAt);
        var evt = Assert.IsType<PaymentSucceededDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal("cs_test_123", evt.PaymentReference);
        Assert.Equal("pi_test_999", evt.ExternalPaymentIntentId);

        // Idempotent replay
        payment.ClearDomainEvents();
        Assert.False(payment.MarkSucceeded("pi_test_999", Money.From(155.52m, Currency.Usd), Now.AddMinutes(3)));
        Assert.Empty(payment.DomainEvents);
    }

    [Fact]
    public void MarkSucceeded_rejects_mismatched_amount_or_currency()
    {
        var payment = CreateSamplePayment(100.00m, "USD");

        Assert.Throws<InvalidOperationException>(() =>
            payment.MarkSucceeded("pi_test_1", Money.From(99.99m, Currency.Usd), Now.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() =>
            payment.MarkSucceeded("pi_test_1", Money.From(100.00m, Currency.From("EUR")), Now.AddMinutes(1)));
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    [Fact]
    public void Async_payment_flow_supports_pending_to_processing_to_succeeded_or_failed()
    {
        var successPayment = CreateSamplePayment();
        Assert.True(successPayment.MarkProcessing("pi_async_1", Now.AddMinutes(1)));
        Assert.Equal(PaymentStatus.Processing, successPayment.Status);
        Assert.True(successPayment.MarkSucceeded("pi_async_1", Money.From(155.52m, Currency.Usd), Now.AddHours(2)));
        Assert.Equal(PaymentStatus.Succeeded, successPayment.Status);

        var failedPayment = CreateSamplePayment();
        Assert.True(failedPayment.MarkProcessing("pi_async_2", Now.AddMinutes(1)));
        failedPayment.ClearDomainEvents();
        Assert.True(failedPayment.MarkFailed("insufficient_funds", "Bank transfer failed", "pi_async_2", Now.AddHours(2)));
        Assert.Equal(PaymentStatus.Failed, failedPayment.Status);
        Assert.Equal("insufficient_funds", failedPayment.FailureCode);
        Assert.IsType<PaymentFailedDomainEvent>(Assert.Single(failedPayment.DomainEvents));
    }

    [Fact]
    public void RecordAttemptFailure_tracks_declined_card_without_closing_open_session_and_ignores_terminal_states()
    {
        var payment = CreateSamplePayment();
        payment.AttachCheckoutSession("cs_test_retry", "https://checkout.stripe.com/c/pay/cs_test_retry", Now.AddMinutes(30), null, Now.AddSeconds(1));

        Assert.True(payment.RecordAttemptFailure("pi_retry_1", "card_declined", "Your card was declined.", Now.AddMinutes(1)));
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(1, payment.FailureCount);
        Assert.Equal("card_declined", payment.FailureCode);
        Assert.Equal("pi_retry_1", payment.ExternalPaymentIntentId);
        Assert.True(payment.IsSessionActive(Now.AddMinutes(2)));

        // Customer retries with another card and succeeds!
        Assert.True(payment.MarkSucceeded("pi_retry_1", Money.From(155.52m, Currency.Usd), Now.AddMinutes(3)));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Null(payment.FailureReason);

        // Stale out-of-order failure event after success must be safely ignored
        Assert.False(payment.RecordAttemptFailure("pi_retry_1", "card_declined", "Delayed decline", Now.AddMinutes(4)));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
    }

    [Fact]
    public void Terminal_states_reject_invalid_transitions()
    {
        var payment = CreateSamplePayment();
        payment.MarkSucceeded("pi_done", Money.From(155.52m, Currency.Usd), Now.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() => payment.MarkFailed("err", "Fail", "pi_done", Now.AddMinutes(2)));
        Assert.Throws<InvalidOperationException>(() => payment.MarkExpired(Now.AddMinutes(2)));
        Assert.Throws<InvalidOperationException>(() => payment.MarkCancelled("Cancel", Now.AddMinutes(2)));

        // Succeeded -> Refunded is valid
        payment.ClearDomainEvents();
        Assert.True(payment.MarkRefunded("re_test_1", "Customer return", Now.AddMinutes(5)));
        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal("re_test_1", payment.ExternalRefundId);
        Assert.IsType<PaymentRefundedDomainEvent>(Assert.Single(payment.DomainEvents));

        // Cannot refund a Pending payment
        var pending = CreateSamplePayment();
        Assert.Throws<InvalidOperationException>(() => pending.MarkRefunded("re_bad", "Not paid", Now.AddMinutes(1)));

        // Cannot succeed an Expired payment
        var expired = CreateSamplePayment();
        Assert.True(expired.MarkExpired(Now.AddMinutes(31)));
        Assert.Throws<InvalidOperationException>(() => expired.MarkSucceeded("pi_late", Money.From(155.52m, Currency.Usd), Now.AddMinutes(32)));
    }

    [Fact]
    public void CashOnDelivery_payment_rejects_checkout_sessions_and_supports_cash_confirmation_or_cancellation()
    {
        var payment = Payment.Create(
            PaymentId.New(),
            Guid.NewGuid(),
            "ORD-20261211-COD1",
            "customer-cod",
            Payment.CashOnDeliveryProvider,
            Money.From(95.00m, Currency.Usd),
            Now,
            PaymentMethod.CashOnDelivery);

        Assert.Equal(PaymentMethod.CashOnDelivery, payment.PaymentMethod);
        Assert.Equal(Payment.CashOnDeliveryProvider, payment.Provider);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.False(payment.IsSessionActive(Now));
        Assert.Throws<InvalidOperationException>(() =>
            payment.AttachCheckoutSession("cs_bad", "https://checkout.stripe.com/c/pay/cs_bad", Now.AddMinutes(30), null, Now.AddSeconds(1)));

        Assert.True(payment.MarkSucceeded($"cod-{payment.Id.Value:N}", Money.From(95.00m, Currency.Usd), Now.AddDays(1)));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(Now.AddDays(1), payment.CompletedAt);

        var cancelledCod = Payment.Create(
            PaymentId.New(),
            Guid.NewGuid(),
            "ORD-20261211-COD2",
            "customer-cod",
            Payment.CashOnDeliveryProvider,
            Money.From(50.00m, Currency.Usd),
            Now,
            PaymentMethod.CashOnDelivery);
        Assert.True(cancelledCod.MarkCancelled("Order cancelled before delivery", Now.AddMinutes(5)));
        Assert.Equal(PaymentStatus.Cancelled, cancelledCod.Status);
    }
}
