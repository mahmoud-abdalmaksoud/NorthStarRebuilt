using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Common;
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments.ValueObjects;
using Stripe;
using Stripe.Checkout;

namespace NorthStar.Infrastructure.Payments.Stripe;

/// <summary>
/// Stripe payment provider implementation isolated behind IPaymentGateway.
/// Uses an injected IStripeClient (StripeClient) instead of deprecated global StripeConfiguration.ApiKey,
/// omits PaymentMethodTypes to enable Stripe Dynamic Payment Methods, and verifies webhooks with EventUtility.
/// </summary>
public sealed class StripePaymentGateway(
    StripeOptions options,
    TimeProvider timeProvider,
    IStripeClient? stripeClient = null,
    ILogger<StripePaymentGateway>? logger = null) : IPaymentGateway
{
    public const string Provider = "stripe";

    private readonly ILogger<StripePaymentGateway> _logger = logger ?? NullLogger<StripePaymentGateway>.Instance;
    private readonly IStripeClient? _stripeClient = stripeClient ?? (options.HasApiKey ? new StripeClient(options.ApiKey!) : null);

    public string ProviderName => Provider;

    public async Task<Result<CheckoutSessionResult>> CreateCheckoutSessionAsync(
        CreateCheckoutSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (_stripeClient is null)
        {
            _logger.LogError("Stripe API key is not configured; cannot create Checkout Session for order {OrderId}.", request.OrderId);
            return Result<CheckoutSessionResult>.Failure(PaymentsErrors.GatewayUnavailable);
        }

        if (request.LineItems.Count == 0)
            return Result<CheckoutSessionResult>.Failure(PaymentsErrors.OrderNotPayable);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = ComputeValidExpiresAt(now, request.PreferredExpiresAtUtc, options.CheckoutSessionExpirationMinutes);

        var metadata = new Dictionary<string, string>
        {
            ["order_id"] = request.OrderId.ToString("D"),
            ["order_number"] = request.OrderNumber,
            ["payment_id"] = request.PaymentId.ToString("D"),
            ["customer_id"] = request.CustomerId
        };

        var createOptions = new SessionCreateOptions
        {
            Mode = "payment",
            SuccessUrl = ResolveReturnUrl(options.SuccessUrl, request.OrderId),
            CancelUrl = ResolveReturnUrl(options.CancelUrl, request.OrderId),
            ClientReferenceId = request.OrderId.ToString("D"),
            ExpiresAt = expiresAt,
            IntegrationIdentifier = string.IsNullOrWhiteSpace(options.IntegrationIdentifier)
                ? StripeOptions.DefaultIntegrationIdentifier
                : options.IntegrationIdentifier,
            CustomerEmail = string.IsNullOrWhiteSpace(request.CustomerEmail) ? null : request.CustomerEmail.Trim(),
            Metadata = metadata,
            // Copy metadata to PaymentIntent so payment_intent.payment_failed and charge.refunded can correlate immediately.
            PaymentIntentData = new SessionPaymentIntentDataOptions
            {
                Metadata = new Dictionary<string, string>(metadata)
            },
            // Intentionally omit PaymentMethodTypes to enable Stripe Dynamic Payment Methods.
            LineItems = request.LineItems.Select(item => new SessionLineItemOptions
            {
                Quantity = item.Quantity,
                PriceData = new SessionLineItemPriceDataOptions
                {
                    Currency = item.UnitAmount.Currency.Code.ToLowerInvariant(),
                    UnitAmount = item.UnitAmount.ToMinorUnits(),
                    ProductData = new SessionLineItemPriceDataProductDataOptions
                    {
                        Name = item.Name,
                        Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description
                    }
                }
            }).ToList()
        };

        var requestOptions = new RequestOptions
        {
            IdempotencyKey = request.IdempotencyKey
        };

        try
        {
            var sessionService = new SessionService(_stripeClient);
            var session = await sessionService.CreateAsync(createOptions, requestOptions, cancellationToken);

            if (string.IsNullOrWhiteSpace(session.Id) || string.IsNullOrWhiteSpace(session.Url))
            {
                _logger.LogError("Stripe returned a Checkout Session without Id or Url for order {OrderId}.", request.OrderId);
                return Result<CheckoutSessionResult>.Failure(PaymentsErrors.GatewayUnavailable);
            }

            var sessionExpiresAt = session.ExpiresAt != default
                ? DateTime.SpecifyKind(session.ExpiresAt, DateTimeKind.Utc)
                : expiresAt;

            return Result<CheckoutSessionResult>.Success(new CheckoutSessionResult(
                ProviderName,
                session.Id,
                session.Url,
                session.PaymentIntentId,
                session.Status ?? "open",
                sessionExpiresAt));
        }
        catch (StripeException exception)
        {
            _logger.LogError(
                "Stripe API error creating Checkout Session for order {OrderId}. HttpStatus={StatusCode}, StripeCode={StripeCode}, StripeType={StripeType}",
                request.OrderId, (int)exception.HttpStatusCode, exception.StripeError?.Code, exception.StripeError?.Type);
            return Result<CheckoutSessionResult>.Failure(MapStripeException(exception, "Failed to create Stripe Checkout Session."));
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "Network error communicating with Stripe while creating Checkout Session for order {OrderId}.", request.OrderId);
            return Result<CheckoutSessionResult>.Failure(PaymentsErrors.GatewayUnavailable);
        }
    }

    public async Task<Result<bool>> ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (_stripeClient is null)
            return Result<bool>.Failure(PaymentsErrors.GatewayUnavailable);

        if (string.IsNullOrWhiteSpace(sessionId))
            return Result<bool>.Success(false);

        try
        {
            var sessionService = new SessionService(_stripeClient);
            await sessionService.ExpireAsync(sessionId.Trim(), options: null, requestOptions: null, cancellationToken);
            return Result<bool>.Success(true);
        }
        catch (StripeException exception) when (IsSessionAlreadyClosedError(exception))
        {
            _logger.LogDebug("Stripe Checkout Session {SessionId} was already closed/expired.", sessionId);
            return Result<bool>.Success(false);
        }
        catch (StripeException exception)
        {
            _logger.LogWarning(
                "Stripe API error expiring Checkout Session {SessionId}. HttpStatus={StatusCode}, StripeCode={StripeCode}",
                sessionId, (int)exception.HttpStatusCode, exception.StripeError?.Code);
            return Result<bool>.Failure(MapStripeException(exception, "Failed to expire Stripe Checkout Session."));
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Network error expiring Stripe Checkout Session {SessionId}.", sessionId);
            return Result<bool>.Failure(PaymentsErrors.GatewayUnavailable);
        }
    }

    public async Task<Result<GatewayRefundResult>> RefundPaymentAsync(
        GatewayRefundRequest request,
        CancellationToken cancellationToken)
    {
        if (_stripeClient is null)
            return Result<GatewayRefundResult>.Failure(PaymentsErrors.GatewayUnavailable);

        var createOptions = new RefundCreateOptions
        {
            PaymentIntent = request.PaymentIntentId,
            Amount = request.Amount.ToMinorUnits(),
            Reason = "requested_by_customer",
            Metadata = new Dictionary<string, string>
            {
                ["order_id"] = request.OrderId.ToString("D"),
                ["payment_id"] = request.PaymentId.ToString("D"),
                ["refund_reason"] = request.Reason.Length > 250 ? request.Reason[..250] : request.Reason
            }
        };

        var requestOptions = new RequestOptions
        {
            IdempotencyKey = request.IdempotencyKey
        };

        try
        {
            var refundService = new RefundService(_stripeClient);
            var refund = await refundService.CreateAsync(createOptions, requestOptions, cancellationToken);
            return Result<GatewayRefundResult>.Success(new GatewayRefundResult(
                ProviderName,
                refund.Id,
                refund.Status ?? "succeeded"));
        }
        catch (StripeException exception)
        {
            _logger.LogError(
                "Stripe API error refunding PaymentIntent {PaymentIntentId} for order {OrderId}. HttpStatus={StatusCode}, StripeCode={StripeCode}",
                request.PaymentIntentId, request.OrderId, (int)exception.HttpStatusCode, exception.StripeError?.Code);
            return Result<GatewayRefundResult>.Failure(MapStripeException(exception, "Failed to process Stripe refund."));
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "Network error communicating with Stripe while refunding order {OrderId}.", request.OrderId);
            return Result<GatewayRefundResult>.Failure(PaymentsErrors.GatewayUnavailable);
        }
    }

    public Result<VerifiedWebhookEvent> VerifyAndParseWebhook(string rawPayload, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(rawPayload) ||
            string.IsNullOrWhiteSpace(signatureHeader) ||
            string.IsNullOrWhiteSpace(options.WebhookSecret))
        {
            _logger.LogWarning("Stripe webhook rejected: missing raw payload, Stripe-Signature header, or configured WebhookSecret.");
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookSignature);
        }

        Event stripeEvent;
        try
        {
            var tolerance = options.WebhookToleranceSeconds > 0 ? options.WebhookToleranceSeconds : 300;
            stripeEvent = EventUtility.ConstructEvent(
                rawPayload,
                signatureHeader,
                options.WebhookSecret,
                tolerance: tolerance,
                throwOnApiVersionMismatch: false);
        }
        catch (StripeException exception)
        {
            _logger.LogWarning("Stripe webhook signature verification failed: {ErrorMessage}", exception.Message);
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookSignature);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Stripe webhook payload parsing failed.");
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookPayload);
        }

        if (string.IsNullOrWhiteSpace(stripeEvent.Id) || string.IsNullOrWhiteSpace(stripeEvent.Type))
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookPayload);

        var occurredAt = stripeEvent.Created != default
            ? DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc)
            : timeProvider.GetUtcNow().UtcDateTime;

        return stripeEvent.Type switch
        {
            EventTypes.CheckoutSessionCompleted =>
                ParseCheckoutSessionEvent(stripeEvent, WebhookEventKind.CheckoutSessionCompleted, occurredAt),

            EventTypes.CheckoutSessionAsyncPaymentSucceeded =>
                ParseCheckoutSessionEvent(stripeEvent, WebhookEventKind.CheckoutSessionAsyncPaymentSucceeded, occurredAt),

            EventTypes.CheckoutSessionAsyncPaymentFailed =>
                ParseCheckoutSessionEvent(stripeEvent, WebhookEventKind.CheckoutSessionAsyncPaymentFailed, occurredAt),

            EventTypes.CheckoutSessionExpired =>
                ParseCheckoutSessionEvent(stripeEvent, WebhookEventKind.CheckoutSessionExpired, occurredAt),

            EventTypes.PaymentIntentPaymentFailed =>
                ParsePaymentIntentFailedEvent(stripeEvent, occurredAt),

            EventTypes.ChargeRefunded =>
                ParseChargeRefundedEvent(stripeEvent, occurredAt),

            _ => Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
                ProviderName,
                stripeEvent.Id,
                stripeEvent.Type,
                WebhookEventKind.Unhandled,
                PaymentId: null,
                OrderId: null,
                ExternalSessionId: null,
                ExternalPaymentIntentId: null,
                ExternalRefundId: null,
                SessionPaymentStatus: null,
                Amount: null,
                Currency: null,
                FailureCode: null,
                FailureReason: null,
                OccurredAtUtc: occurredAt))
        };
    }

    private Result<VerifiedWebhookEvent> ParseCheckoutSessionEvent(
        Event stripeEvent, WebhookEventKind kind, DateTime occurredAt)
    {
        if (stripeEvent.Data.Object is not Session session)
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookPayload);

        var (paymentId, orderId) = ExtractIdentifiers(session.Metadata, session.ClientReferenceId);
        var (amount, currencyCode) = ConvertMinorUnits(session.AmountTotal, session.Currency);

        return Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            ProviderName,
            stripeEvent.Id,
            stripeEvent.Type,
            kind,
            paymentId,
            orderId,
            ExternalSessionId: session.Id,
            ExternalPaymentIntentId: session.PaymentIntentId,
            ExternalRefundId: null,
            SessionPaymentStatus: session.PaymentStatus,
            Amount: amount,
            Currency: currencyCode,
            FailureCode: kind == WebhookEventKind.CheckoutSessionAsyncPaymentFailed ? "async_payment_failed" : null,
            FailureReason: kind == WebhookEventKind.CheckoutSessionAsyncPaymentFailed
                ? "Asynchronous payment failed at Stripe."
                : null,
            OccurredAtUtc: occurredAt));
    }

    private Result<VerifiedWebhookEvent> ParsePaymentIntentFailedEvent(Event stripeEvent, DateTime occurredAt)
    {
        if (stripeEvent.Data.Object is not PaymentIntent intent)
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookPayload);

        var (paymentId, orderId) = ExtractIdentifiers(intent.Metadata, null);
        var (amount, currencyCode) = ConvertMinorUnits(intent.Amount, intent.Currency);
        var failureCode = intent.LastPaymentError?.DeclineCode
            ?? intent.LastPaymentError?.Code
            ?? "payment_failed";
        var failureReason = intent.LastPaymentError?.Message
            ?? "Payment failed at Stripe.";

        return Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            ProviderName,
            stripeEvent.Id,
            stripeEvent.Type,
            WebhookEventKind.PaymentIntentPaymentFailed,
            paymentId,
            orderId,
            ExternalSessionId: null,
            ExternalPaymentIntentId: intent.Id,
            ExternalRefundId: null,
            SessionPaymentStatus: null,
            Amount: amount,
            Currency: currencyCode,
            FailureCode: failureCode,
            FailureReason: failureReason,
            OccurredAtUtc: occurredAt));
    }

    private Result<VerifiedWebhookEvent> ParseChargeRefundedEvent(Event stripeEvent, DateTime occurredAt)
    {
        if (stripeEvent.Data.Object is not Charge charge)
            return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookPayload);

        var (paymentId, orderId) = ExtractIdentifiers(charge.Metadata, null);
        var latestRefund = charge.Refunds?.Data?
            .OrderByDescending(r => r.Created)
            .FirstOrDefault();
        var refundAmountMinor = latestRefund?.Amount ?? charge.AmountRefunded;
        var (amount, currencyCode) = ConvertMinorUnits(refundAmountMinor, latestRefund?.Currency ?? charge.Currency);
        var refundId = latestRefund?.Id;
        bool? isFullRefund = charge.Amount > 0
            ? charge.Refunded && charge.AmountRefunded >= charge.Amount
            : (charge.Refunded ? true : null);

        return Result<VerifiedWebhookEvent>.Success(new VerifiedWebhookEvent(
            ProviderName,
            stripeEvent.Id,
            stripeEvent.Type,
            WebhookEventKind.ChargeRefunded,
            paymentId,
            orderId,
            ExternalSessionId: null,
            ExternalPaymentIntentId: charge.PaymentIntentId,
            ExternalRefundId: refundId,
            SessionPaymentStatus: null,
            Amount: amount,
            Currency: currencyCode,
            FailureCode: null,
            FailureReason: "Refund confirmed by Stripe.",
            OccurredAtUtc: occurredAt,
            IsFullRefund: isFullRefund));
    }

    public static DateTime ComputeValidExpiresAt(
        DateTime utcNow,
        DateTime? preferredExpiresAtUtc,
        int configuredMinutes)
    {
        // Stripe enforces 30 minutes <= expires_at - now <= 24 hours. Add a 60-second safety margin for clock skew.
        var minExpiry = utcNow.AddMinutes(StripeOptions.MinCheckoutSessionExpirationMinutes + 1);
        var maxExpiry = utcNow.AddMinutes(StripeOptions.MaxCheckoutSessionExpirationMinutes - 1);

        var clampedConfigured = Math.Clamp(
            configuredMinutes,
            StripeOptions.MinCheckoutSessionExpirationMinutes,
            StripeOptions.MaxCheckoutSessionExpirationMinutes);

        var target = preferredExpiresAtUtc.HasValue && preferredExpiresAtUtc.Value > minExpiry
            ? preferredExpiresAtUtc.Value
            : utcNow.AddMinutes(clampedConfigured);

        if (target < minExpiry) return minExpiry;
        if (target > maxExpiry) return maxExpiry;
        return DateTime.SpecifyKind(target, DateTimeKind.Utc);
    }

    private static string ResolveReturnUrl(string template, Guid orderId) =>
        template.Replace("{ORDER_ID}", orderId.ToString("D"), StringComparison.OrdinalIgnoreCase);

    private static (Guid? PaymentId, Guid? OrderId) ExtractIdentifiers(
        Dictionary<string, string>? metadata,
        string? clientReferenceId)
    {
        Guid? paymentId = null;
        Guid? orderId = null;

        if (metadata is not null)
        {
            if (metadata.TryGetValue("payment_id", out var rawPaymentId) && Guid.TryParse(rawPaymentId, out var parsedPaymentId))
                paymentId = parsedPaymentId;

            if (metadata.TryGetValue("order_id", out var rawOrderId) && Guid.TryParse(rawOrderId, out var parsedOrderId))
                orderId = parsedOrderId;
        }

        if (!orderId.HasValue && !string.IsNullOrWhiteSpace(clientReferenceId) && Guid.TryParse(clientReferenceId, out var refOrderId))
            orderId = refOrderId;

        return (paymentId, orderId);
    }

    private static (decimal? Amount, string? CurrencyCode) ConvertMinorUnits(long? minorUnits, string? rawCurrency)
    {
        if (!minorUnits.HasValue || string.IsNullOrWhiteSpace(rawCurrency))
            return (null, null);

        try
        {
            var currency = Currency.From(rawCurrency);
            return (currency.FromMinorUnits(minorUnits.Value), currency.Code);
        }
        catch (ArgumentException)
        {
            return (null, null);
        }
    }

    private static bool IsSessionAlreadyClosedError(StripeException exception) =>
        exception.StripeError?.Code is "checkout_session_expired" or "resource_missing" ||
        (exception.StripeError?.Message?.Contains("cannot be expired", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (exception.StripeError?.Message?.Contains("already expired", StringComparison.OrdinalIgnoreCase) ?? false);

    private static Error MapStripeException(StripeException exception, string fallbackMessage)
    {
        var code = exception.StripeError?.Code;
        var type = exception.StripeError?.Type;
        if (type is "api_connection_error" or "api_error" or "rate_limit_error")
            return PaymentsErrors.GatewayUnavailable;

        var safeMessage = string.IsNullOrWhiteSpace(code)
            ? fallbackMessage
            : $"{fallbackMessage} (provider code: {code}).";

        return PaymentsErrors.GatewayFailed(safeMessage);
    }
}
