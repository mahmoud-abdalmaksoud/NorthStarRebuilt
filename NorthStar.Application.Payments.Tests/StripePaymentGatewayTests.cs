using System.Security.Cryptography;
using System.Text;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Infrastructure.Payments.Stripe;
using Xunit;

namespace NorthStar.Application.Payments.Tests;

public sealed class StripePaymentGatewayTests
{
    private const string TestWebhookSecret = "whsec_test_unit_verification_secret_123456";

    private static string ComputeStripeSignatureHeader(string rawPayload, string secret, long? unixTimestamp = null)
    {
        var ts = unixTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signedPayload = $"{ts}.{rawPayload}";
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signedPayload));
        var signature = Convert.ToHexString(mac).ToLowerInvariant();
        return $"t={ts},v1={signature}";
    }

    private static StripePaymentGateway CreateGateway(string? webhookSecret = TestWebhookSecret, string? apiKey = null) =>
        new(
            new StripeOptions
            {
                ApiKey = apiKey,
                WebhookSecret = webhookSecret,
                WebhookToleranceSeconds = 300
            },
            TimeProvider.System);

    [Fact]
    public void VerifyAndParseWebhook_parses_signed_checkout_session_completed_with_minor_unit_conversion()
    {
        var gateway = CreateGateway();
        var orderId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        var payload = $$"""
        {
          "id": "evt_test_cs_completed_1",
          "object": "event",
          "api_version": "2026-11-18.endive",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "checkout.session.completed",
          "data": {
            "object": {
              "id": "cs_test_abc123",
              "object": "checkout.session",
              "amount_total": 15552,
              "currency": "usd",
              "payment_intent": "pi_test_xyz789",
              "payment_status": "paid",
              "status": "complete",
              "client_reference_id": "{{orderId:D}}",
              "metadata": {
                "order_id": "{{orderId:D}}",
                "payment_id": "{{paymentId:D}}"
              }
            }
          }
        }
        """;

        var sigHeader = ComputeStripeSignatureHeader(payload, TestWebhookSecret);
        var result = gateway.VerifyAndParseWebhook(payload, sigHeader);

        Assert.True(result.IsSuccess);
        var evt = result.Value;
        Assert.Equal("stripe", evt.Provider);
        Assert.Equal("evt_test_cs_completed_1", evt.ProviderEventId);
        Assert.Equal(WebhookEventKind.CheckoutSessionCompleted, evt.Kind);
        Assert.Equal(paymentId, evt.PaymentId);
        Assert.Equal(orderId, evt.OrderId);
        Assert.Equal("cs_test_abc123", evt.ExternalSessionId);
        Assert.Equal("pi_test_xyz789", evt.ExternalPaymentIntentId);
        Assert.Equal("paid", evt.SessionPaymentStatus);
        Assert.Equal(155.52m, evt.Amount);
        Assert.Equal("USD", evt.Currency);
    }

    [Fact]
    public void VerifyAndParseWebhook_parses_signed_payment_intent_payment_failed_with_decline_details()
    {
        var gateway = CreateGateway();
        var orderId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        var payload = $$"""
        {
          "id": "evt_test_pi_failed_1",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "payment_intent.payment_failed",
          "data": {
            "object": {
              "id": "pi_test_declined_1",
              "object": "payment_intent",
              "amount": 5000,
              "currency": "usd",
              "metadata": {
                "order_id": "{{orderId:D}}",
                "payment_id": "{{paymentId:D}}"
              },
              "last_payment_error": {
                "code": "card_declined",
                "decline_code": "insufficient_funds",
                "message": "Your card has insufficient funds."
              }
            }
          }
        }
        """;

        var sigHeader = ComputeStripeSignatureHeader(payload, TestWebhookSecret);
        var result = gateway.VerifyAndParseWebhook(payload, sigHeader);

        Assert.True(result.IsSuccess);
        Assert.Equal(WebhookEventKind.PaymentIntentPaymentFailed, result.Value.Kind);
        Assert.Equal("pi_test_declined_1", result.Value.ExternalPaymentIntentId);
        Assert.Equal("insufficient_funds", result.Value.FailureCode);
        Assert.Equal("Your card has insufficient funds.", result.Value.FailureReason);
        Assert.Equal(50.00m, result.Value.Amount);
        Assert.Equal(paymentId, result.Value.PaymentId);
        Assert.Equal(orderId, result.Value.OrderId);
    }

    [Fact]
    public void VerifyAndParseWebhook_rejects_tampered_signature_expired_timestamp_and_missing_secret()
    {
        var payload = """{"id":"evt_bad","object":"event","type":"checkout.session.completed","data":{"object":{"id":"cs_1","object":"checkout.session"}}}""";

        var gateway = CreateGateway();
        var badSig = gateway.VerifyAndParseWebhook(payload, $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=deadbeef");
        Assert.False(badSig.IsSuccess);
        Assert.Contains(badSig.Errors, e => e.Code == PaymentsErrors.InvalidWebhookSignature.Code);

        // Timestamp older than 300s tolerance
        var staleTs = DateTimeOffset.UtcNow.AddMinutes(-15).ToUnixTimeSeconds();
        var staleSig = ComputeStripeSignatureHeader(payload, TestWebhookSecret, staleTs);
        var staleResult = gateway.VerifyAndParseWebhook(payload, staleSig);
        Assert.False(staleResult.IsSuccess);
        Assert.Contains(staleResult.Errors, e => e.Code == PaymentsErrors.InvalidWebhookSignature.Code);

        // Missing WebhookSecret must fail closed
        var unconfigured = CreateGateway(webhookSecret: null);
        var validSig = ComputeStripeSignatureHeader(payload, TestWebhookSecret);
        var closedResult = unconfigured.VerifyAndParseWebhook(payload, validSig);
        Assert.False(closedResult.IsSuccess);
        Assert.Contains(closedResult.Errors, e => e.Code == PaymentsErrors.InvalidWebhookSignature.Code);
    }

    [Fact]
    public void VerifyAndParseWebhook_marks_unrecognized_event_types_as_unhandled()
    {
        var gateway = CreateGateway();
        var payload = $$"""
        {
          "id": "evt_test_other_1",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "customer.created",
          "data": { "object": { "id": "cus_123", "object": "customer" } }
        }
        """;

        var sigHeader = ComputeStripeSignatureHeader(payload, TestWebhookSecret);
        var result = gateway.VerifyAndParseWebhook(payload, sigHeader);

        Assert.True(result.IsSuccess);
        Assert.Equal(WebhookEventKind.Unhandled, result.Value.Kind);
        Assert.Equal("customer.created", result.Value.RawEventType);
    }

    [Fact]
    public void ComputeValidExpiresAt_enforces_stripe_30_minute_minimum_and_24_hour_maximum()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

        // 15-minute reservation TTL must be clamped up to >= 31 minutes (Stripe rejects < 30 min)
        var shortExpiry = StripePaymentGateway.ComputeValidExpiresAt(now, now.AddMinutes(15), 30);
        Assert.True(shortExpiry >= now.AddMinutes(30));

        // 48-hour expiry must be clamped down to < 24 hours (Stripe rejects > 24 hours)
        var longExpiry = StripePaymentGateway.ComputeValidExpiresAt(now, now.AddHours(48), 30);
        Assert.True(longExpiry <= now.AddHours(24));
    }
}
