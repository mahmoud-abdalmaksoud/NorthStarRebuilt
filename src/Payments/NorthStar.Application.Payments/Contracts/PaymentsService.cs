using MediatR;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Commands;

namespace NorthStar.Application.Payments.Contracts;

internal sealed class PaymentsService(
    ISender sender,
    IPaymentGateway paymentGateway) : IPaymentsService
{
    public string ActiveProviderName => paymentGateway.ProviderName;

    public Task<Result<InitiatedCheckoutPaymentDto>> InitiateCheckoutPaymentAsync(
        OrderPaymentSnapshot orderSnapshot,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        sender.Send(new InitiateCheckoutPaymentFromSnapshotCommand(orderSnapshot, idempotencyKey), cancellationToken);

    public Task<Result<CashOnDeliveryPaymentDto>> CreateCashOnDeliveryPaymentAsync(
        OrderPaymentSnapshot orderSnapshot,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        sender.Send(new CreateCashOnDeliveryPaymentCommand(orderSnapshot, idempotencyKey), cancellationToken);

    public Task<Result<ConfirmedCashOnDeliveryPaymentDto>> ConfirmCashOnDeliveryPaymentAsync(
        ConfirmCashOnDeliveryPaymentRequest request,
        CancellationToken cancellationToken) =>
        sender.Send(new ConfirmCashOnDeliveryPaymentCommand(
            request.OrderId,
            request.Amount,
            request.Currency,
            request.ActorId,
            request.Notes), cancellationToken);

    public Task<Result<bool>> CancelOrderPaymentAsync(
        Guid orderId,
        string? paymentReference,
        string reason,
        CancellationToken cancellationToken) =>
        sender.Send(new CancelOrderPaymentCommand(orderId, paymentReference, reason), cancellationToken);

    public Task<Result<RefundedOrderPaymentDto>> RefundOrderPaymentAsync(
        RefundOrderPaymentRequest request,
        CancellationToken cancellationToken) =>
        sender.Send(new RefundOrderPaymentCommand(
            request.OrderId,
            request.PaymentReference,
            request.Amount,
            request.Currency,
            request.Reason,
            request.IdempotencyKey), cancellationToken);
}
