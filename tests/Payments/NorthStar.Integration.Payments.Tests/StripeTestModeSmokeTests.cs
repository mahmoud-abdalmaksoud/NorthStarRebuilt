using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments.ValueObjects;
using NorthStar.Infrastructure.Payments.Stripe;
using Xunit;

namespace NorthStar.Integration.Payments.Tests;

/// <summary>
/// Tier 3 — Real Stripe Test Mode verification against Stripe's live Sandbox/Test API.
/// Distinct from Tier 1 unit tests and Tier 2 mocked-outbound SQL Server integration tests.
/// Runs only when NORTHSTAR_STRIPE_TEST_API_KEY is supplied with a test key (rk_test_... or sk_test_...).
/// </summary>
[Trait("Category", "LiveIntegration")]
public sealed class StripeTestModeSmokeTests
{
    public sealed class StripeTestModeFactAttribute : FactAttribute
    {
        public StripeTestModeFactAttribute()
        {
            var key = Environment.GetEnvironmentVariable("NORTHSTAR_STRIPE_TEST_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
            {
                Skip = "Tier 3 live Stripe Test Mode test skipped: set NORTHSTAR_STRIPE_TEST_API_KEY (rk_test_... or sk_test_...) to run against Stripe Sandbox API.";
                return;
            }

            if (!key.StartsWith("rk_test_", StringComparison.Ordinal) &&
                !key.StartsWith("sk_test_", StringComparison.Ordinal))
            {
                Skip = "Refusing to run Tier 3 test with a non-test Stripe API key. Only rk_test_* or sk_test_* keys are permitted.";
            }
        }
    }

    [StripeTestModeFact]
    public async Task StripePaymentGateway_creates_and_expires_real_checkout_session_in_stripe_test_mode()
    {
        var apiKey = Environment.GetEnvironmentVariable("NORTHSTAR_STRIPE_TEST_API_KEY")!;
        var gateway = new StripePaymentGateway(
            new StripeOptions
            {
                ApiKey = apiKey,
                SuccessUrl = "https://localhost:7137/checkout/success?session_id={CHECKOUT_SESSION_ID}&order_id={ORDER_ID}",
                CancelUrl = "https://localhost:7137/checkout/cancel?order_id={ORDER_ID}",
                CheckoutSessionExpirationMinutes = 30
            },
            TimeProvider.System);

        var paymentId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var amount = Money.From(49.99m, Currency.Usd);

        var createResult = await gateway.CreateCheckoutSessionAsync(
            new CreateCheckoutSessionRequest(
                paymentId,
                orderId,
                $"ORD-LIVE-TEST-{orderId.ToString("N")[..6].ToUpperInvariant()}",
                "stripe-test-customer",
                amount,
                [new CheckoutLineItemRequest("Alpine Parka (Test Mode)", "Size M / Navy", amount, 1)],
                $"live-test-{paymentId:N}",
                "test-customer@example.com"),
            CancellationToken.None);

        Assert.True(createResult.IsSuccess, string.Join("; ", createResult.Errors.Select(e => $"{e.Code}: {e.Message}")));
        Assert.StartsWith("cs_test_", createResult.Value.SessionId);
        Assert.StartsWith("https://checkout.stripe.com/", createResult.Value.CheckoutUrl);

        // Clean up the test Checkout Session immediately by expiring it in Stripe Test Mode.
        var expireResult = await gateway.ExpireCheckoutSessionAsync(createResult.Value.SessionId, CancellationToken.None);
        Assert.True(expireResult.IsSuccess);
        Assert.True(expireResult.Value);
    }
}
