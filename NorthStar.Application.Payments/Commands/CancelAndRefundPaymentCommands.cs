using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Commands;

public sealed record CancelOrderPaymentCommand(
    Guid OrderId,
    string? PaymentReference,
    string Reason) : PaymentsRequest<bool>;

public sealed class CancelOrderPaymentCommandValidator : AbstractValidator<CancelOrderPaymentCommand>
{
    public CancelOrderPaymentCommandValidator()
    {
        RuleFor(c => c).Must(c => c.OrderId != Guid.Empty || !string.IsNullOrWhiteSpace(c.PaymentReference))
            .WithMessage("Either OrderId or PaymentReference must be provided.");
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(Payment.ReasonMaxLength);
    }
}

internal sealed class CancelOrderPaymentCommandHandler(
    IPaymentRepository paymentRepository,
    PaymentsCommandExecutor executor,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<CancelOrderPaymentCommandHandler> logger)
    : IRequestHandler<CancelOrderPaymentCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(CancelOrderPaymentCommand request, CancellationToken cancellationToken)
    {
        string? sessionToExpire = null;

        var cancelResult = await executor.ExecuteAsync(async ct =>
        {
            Payment? payment = null;
            if (!string.IsNullOrWhiteSpace(request.PaymentReference))
            {
                payment = await paymentRepository.GetBySessionIdForUpdateAsync(request.PaymentReference, ct)
                    ?? await paymentRepository.GetByPaymentIntentIdForUpdateAsync(request.PaymentReference, ct);
            }

            if (payment is null && request.OrderId != Guid.Empty)
            {
                payment = await paymentRepository.GetLatestByOrderIdForUpdateAsync(request.OrderId, ct);
            }

            if (payment is null)
                return Result<bool>.Success(false);

            if (payment.Status != PaymentStatus.Pending)
                return Result<bool>.Success(false);

            sessionToExpire = payment.PaymentMethod == PaymentMethod.Stripe ? payment.ExternalSessionId : null;
            payment.MarkCancelled(request.Reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<bool>.Success(true);
        }, cancellationToken);

        if (cancelResult.IsSuccess && !string.IsNullOrWhiteSpace(sessionToExpire))
        {
            try
            {
                var expireResult = await paymentGateway.ExpireCheckoutSessionAsync(sessionToExpire, CancellationToken.None);
                if (!expireResult.IsSuccess)
                {
                    logger.LogWarning(
                        "Payment cancelled locally for order {OrderId}, but expiring provider session {SessionId} returned errors: {Errors}",
                        request.OrderId, sessionToExpire, string.Join("; ", expireResult.Errors.Select(e => e.Code)));
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Payment cancelled locally for order {OrderId}, but expiring provider session {SessionId} threw an exception.",
                    request.OrderId, sessionToExpire);
            }
        }

        return cancelResult;
    }
}

public sealed record RefundOrderPaymentCommand(
    Guid OrderId,
    string? PaymentReference,
    decimal Amount,
    string Currency,
    string Reason,
    string IdempotencyKey) : PaymentsRequest<RefundedOrderPaymentDto>;

public sealed class RefundOrderPaymentCommandValidator : AbstractValidator<RefundOrderPaymentCommand>
{
    public RefundOrderPaymentCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Amount).GreaterThan(0m);
        RuleFor(c => c.Currency).NotEmpty().Length(Currency.CodeLength);
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(Payment.ReasonMaxLength);
        RuleFor(c => c.IdempotencyKey).NotEmpty().MaximumLength(128);
    }
}

internal sealed class RefundOrderPaymentCommandHandler(
    IPaymentReadRepository paymentReadRepository,
    IPaymentRepository paymentRepository,
    PaymentsCommandExecutor executor,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<RefundOrderPaymentCommandHandler> logger,
    IPaymentLedgerStore? ledgerStore = null)
    : IRequestHandler<RefundOrderPaymentCommand, Result<RefundedOrderPaymentDto>>
{
    public async Task<Result<RefundedOrderPaymentDto>> Handle(
        RefundOrderPaymentCommand request, CancellationToken cancellationToken)
    {
        // Step 1: Locate payment outside DB transaction before calling Stripe Refund API.
        var snapshot = !string.IsNullOrWhiteSpace(request.PaymentReference)
            ? await paymentReadRepository.GetBySessionIdAsync(request.PaymentReference, cancellationToken)
              ?? await paymentReadRepository.GetLatestByOrderIdAsync(request.OrderId, cancellationToken)
            : await paymentReadRepository.GetLatestByOrderIdAsync(request.OrderId, cancellationToken);

        if (snapshot is null)
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

        if (snapshot.Status == PaymentStatus.Refunded && !string.IsNullOrWhiteSpace(snapshot.ExternalRefundId))
        {
            return Result<RefundedOrderPaymentDto>.Success(new RefundedOrderPaymentDto(
                snapshot.Id.Value, snapshot.Provider, snapshot.ExternalRefundId, "refunded"));
        }

        if (snapshot.PaymentMethod == PaymentMethod.CashOnDelivery)
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.RefundNotAllowed);

        if (snapshot.Status != PaymentStatus.Succeeded || string.IsNullOrWhiteSpace(snapshot.ExternalPaymentIntentId))
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.RefundNotAllowed);

        Money refundMoney;
        try
        {
            refundMoney = Money.From(request.Amount, Currency.From(request.Currency));
        }
        catch (ArgumentException)
        {
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.PaymentAmountMismatch);
        }

        if (!string.Equals(refundMoney.Currency.Code, snapshot.Currency.Code, StringComparison.Ordinal) ||
            refundMoney.Amount > snapshot.Amount.Amount)
        {
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.PaymentAmountMismatch);
        }

        // Step 1b: Persist durable RefundOperation BEFORE invoking Stripe outside DB transaction.
        RefundOperationState? refundOp = null;
        if (ledgerStore is not null)
        {
            refundOp = await ledgerStore.CreatePendingRefundOperationAsync(
                snapshot.Id.Value,
                snapshot.OrderId,
                request.IdempotencyKey,
                refundMoney.Amount,
                refundMoney.Currency.Code,
                request.Reason,
                actorId: null,
                traceId: System.Diagnostics.Activity.Current?.Id,
                utcNow: timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken);

            if (refundOp.Status == "Succeeded" && !string.IsNullOrWhiteSpace(refundOp.ProviderRefundId))
            {
                return Result<RefundedOrderPaymentDto>.Success(new RefundedOrderPaymentDto(
                    snapshot.Id.Value, snapshot.Provider, refundOp.ProviderRefundId, "succeeded"));
            }
        }

        // Step 2: Issue refund with payment provider OUTSIDE DB transaction.
        Result<GatewayRefundResult> gatewayResult;
        try
        {
            gatewayResult = await paymentGateway.RefundPaymentAsync(
                new GatewayRefundRequest(
                    snapshot.Id.Value,
                    snapshot.OrderId,
                    snapshot.ExternalPaymentIntentId,
                    refundMoney,
                    request.Reason,
                    request.IdempotencyKey),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Provider refund threw an exception for payment {PaymentId}, order {OrderId}.",
                snapshot.Id.Value, snapshot.OrderId);
            if (ledgerStore is not null && refundOp is not null)
            {
                await ledgerStore.UpdateRefundOperationAsync(
                    refundOp.Id, "Ambiguous", null, "payments.refund_ambiguous", exception.Message,
                    timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
            }
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.RefundFailed);
        }

        if (!gatewayResult.IsSuccess)
        {
            var errCodes = string.Join(",", gatewayResult.Errors.Select(e => e.Code));
            logger.LogWarning("Provider refund failed for payment {PaymentId}, order {OrderId}. ErrorCodes={ErrorCodes}",
                snapshot.Id.Value, snapshot.OrderId, errCodes);
            if (ledgerStore is not null && refundOp is not null)
            {
                await ledgerStore.UpdateRefundOperationAsync(
                    refundOp.Id, "Failed", null, errCodes,
                    string.Join("; ", gatewayResult.Errors.Select(e => e.Message)),
                    timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
            }
            return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.RefundFailed);
        }

        var refund = gatewayResult.Value;
        if (ledgerStore is not null && refundOp is not null)
        {
            await ledgerStore.UpdateRefundOperationAsync(
                refundOp.Id, "Succeeded", refund.RefundId, null, null,
                timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        }

        // Step 3: Atomically transition Payment -> Refunded and record ledger transaction.
        return await executor.ExecuteAsync(async ct =>
        {
            var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
            var payment = await paymentRepository.GetByIdForUpdateAsync(snapshot.Id, ct);
            if (payment is null)
                return Result<RefundedOrderPaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

            if (ledgerStore is not null)
            {
                var refundTxId = $"ref-{refund.RefundId}";
                if (!await ledgerStore.TransactionExistsAsync(refundTxId, ct))
                {
                    ledgerStore.StageTransaction(new PaymentTransactionWrite(
                        payment.Id.Value,
                        payment.OrderId,
                        payment.CustomerId,
                        TransactionType: "Refund",
                        IsPrimaryPayment: true,
                        Provider: payment.Provider,
                        ProviderTransactionId: refundTxId,
                        Amount: refundMoney.Amount,
                        Currency: refundMoney.Currency.Code,
                        IsPartialRefund: refundMoney.Amount < payment.Amount.Amount,
                        IsExternallyInitiated: false,
                        IsLiveMode: false,
                        Reason: request.Reason,
                        ProviderOccurredAtUtc: nowUtc,
                        RecordedAtUtc: nowUtc));
                }
            }

            if (payment.Status == PaymentStatus.Refunded)
            {
                return Result<RefundedOrderPaymentDto>.Success(new RefundedOrderPaymentDto(
                    payment.Id.Value, payment.Provider, payment.ExternalRefundId ?? refund.RefundId, refund.Status));
            }

            payment.MarkRefunded(refund.RefundId, request.Reason, nowUtc);
            return Result<RefundedOrderPaymentDto>.Success(new RefundedOrderPaymentDto(
                payment.Id.Value, payment.Provider, refund.RefundId, refund.Status));
        }, cancellationToken);
    }
}
