using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using OrdersGateway = NorthStar.Application.Orders.Abstractions.IPaymentGateway;

namespace NorthStar.Application.Orders.EventHandlers;

/// <summary>
/// Bridges Orders' IPaymentGateway contract to the dedicated Payments module (IPaymentsService)
/// when Stripe Checkout is the active payment provider. Keeps Orders completely free of Stripe SDK types.
/// </summary>
public sealed class PaymentsModuleOrderGatewayAdapter(IPaymentsService paymentsService) : OrdersGateway
{
    public string ProviderName => paymentsService.ActiveProviderName;

    public async Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(
        CreatePaymentIntentRequest request, CancellationToken cancellationToken)
    {
        var snapshot = request.OrderSnapshot ?? new OrderPaymentSnapshot(
            request.OrderId,
            request.OrderNumber,
            request.CustomerId,
            IsPayable: true,
            Subtotal: request.Amount.Amount,
            DiscountAmount: 0m,
            ShippingCost: 0m,
            TaxAmount: 0m,
            TotalAmount: request.Amount.Amount,
            Currency: request.Amount.Currency.Code,
            CouponCode: null,
            ShippingMethodName: null,
            ReservationExpiresAtUtc: null,
            Items: [new OrderPaymentLineItem($"Order {request.OrderNumber}", null, request.Amount.Amount, 1)]);

        var result = await paymentsService.InitiateCheckoutPaymentAsync(snapshot, request.IdempotencyKey, cancellationToken);
        if (!result.IsSuccess)
            return Result<PaymentIntentResult>.Failure(result.Errors);

        var initiated = result.Value;
        return Result<PaymentIntentResult>.Success(new PaymentIntentResult(
            initiated.Provider,
            initiated.PaymentReference,
            ClientSecret: null,
            initiated.Status,
            initiated.CheckoutUrl,
            initiated.SessionId,
            initiated.ExpiresAtUtc));
    }

    public Task<Result<bool>> CancelPaymentIntentAsync(
        string paymentIntentId, CancellationToken cancellationToken) =>
        CancelPaymentIntentAsync(Guid.Empty, paymentIntentId, cancellationToken);

    public Task<Result<bool>> CancelPaymentIntentAsync(
        Guid orderId, string paymentIntentId, CancellationToken cancellationToken) =>
        paymentsService.CancelOrderPaymentAsync(
            orderId,
            paymentIntentId,
            "Order cancelled or inventory reservation expired.",
            cancellationToken);

    public async Task<Result<RefundPaymentResult>> RefundAsync(
        RefundPaymentRequest request, CancellationToken cancellationToken)
    {
        var result = await paymentsService.RefundOrderPaymentAsync(
            new RefundOrderPaymentRequest(
                request.OrderId,
                request.PaymentIntentId,
                request.Amount.Amount,
                request.Amount.Currency.Code,
                request.Reason,
                request.IdempotencyKey),
            cancellationToken);

        if (!result.IsSuccess)
            return Result<RefundPaymentResult>.Failure(result.Errors);

        return Result<RefundPaymentResult>.Success(new RefundPaymentResult(
            result.Value.Provider,
            result.Value.RefundId,
            result.Value.Status));
    }

    public Result<VerifiedPaymentWebhookEvent> VerifyWebhook(
        string rawPayload, string? signatureHeader, string? timestampHeader, DateTime utcNow) =>
        Result<VerifiedPaymentWebhookEvent>.Failure(OrdersErrors.InvalidWebhookSignature);
}
