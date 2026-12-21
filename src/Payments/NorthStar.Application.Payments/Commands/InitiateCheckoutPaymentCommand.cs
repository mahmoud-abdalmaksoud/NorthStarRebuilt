using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Commands;

/// <summary>
/// Initiates a Stripe Checkout Session for an existing pending order using strictly server-side order data.
/// If an active unexpired session already exists for the order, returns it idempotently.
/// </summary>
public sealed record InitiateCheckoutPaymentForOrderCommand(
    Guid OrderId,
    string ActorUserId,
    bool IsAdmin = false,
    string? IdempotencyKey = null) : PaymentsRequest<InitiatedCheckoutPaymentDto>;

public sealed class InitiateCheckoutPaymentForOrderCommandValidator
    : AbstractValidator<InitiateCheckoutPaymentForOrderCommand>
{
    public InitiateCheckoutPaymentForOrderCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.ActorUserId).NotEmpty().MaximumLength(Payment.CustomerIdMaxLength);
        RuleFor(c => c.IdempotencyKey).MaximumLength(128).When(c => !string.IsNullOrWhiteSpace(c.IdempotencyKey));
    }
}

/// <summary>
/// Initiates a checkout payment from a trusted server-side OrderPaymentSnapshot (used internally by Checkout/Orders).
/// </summary>
public sealed record InitiateCheckoutPaymentFromSnapshotCommand(
    OrderPaymentSnapshot OrderSnapshot,
    string IdempotencyKey) : PaymentsRequest<InitiatedCheckoutPaymentDto>;

public sealed class InitiateCheckoutPaymentFromSnapshotCommandValidator
    : AbstractValidator<InitiateCheckoutPaymentFromSnapshotCommand>
{
    public InitiateCheckoutPaymentFromSnapshotCommandValidator()
    {
        RuleFor(c => c.OrderSnapshot).NotNull();
        RuleFor(c => c.OrderSnapshot.OrderId).NotEmpty().When(c => c.OrderSnapshot is not null);
        RuleFor(c => c.OrderSnapshot.OrderNumber).NotEmpty().MaximumLength(Payment.OrderNumberMaxLength)
            .When(c => c.OrderSnapshot is not null);
        RuleFor(c => c.OrderSnapshot.CustomerId).NotEmpty().MaximumLength(Payment.CustomerIdMaxLength)
            .When(c => c.OrderSnapshot is not null);
        RuleFor(c => c.OrderSnapshot.TotalAmount).GreaterThan(0m).When(c => c.OrderSnapshot is not null);
        RuleFor(c => c.OrderSnapshot.Currency).NotEmpty().Length(Currency.CodeLength)
            .When(c => c.OrderSnapshot is not null);
        RuleFor(c => c.IdempotencyKey).NotEmpty().MaximumLength(128);
    }
}

internal sealed class InitiateCheckoutPaymentCoordinator(
    IPaymentRepository paymentRepository,
    IPaymentReadRepository paymentReadRepository,
    PaymentsCommandExecutor executor,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<InitiateCheckoutPaymentCoordinator> logger)
{
    public async Task<Result<InitiatedCheckoutPaymentDto>> InitiateAsync(
        OrderPaymentSnapshot snapshot,
        string? callerIdempotencyKey,
        CancellationToken cancellationToken)
    {
        if (snapshot.PaymentMethod == Domain.Payments.Enums.PaymentMethod.CashOnDelivery)
            return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.CodStripeNotAllowed);

        if (!snapshot.IsPayable)
            return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);

        Currency currency;
        Money totalAmount;
        try
        {
            currency = Currency.From(snapshot.Currency);
            totalAmount = Money.From(snapshot.TotalAmount, currency);
            if (totalAmount.Amount <= 0m)
                return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);
        }
        catch (ArgumentException)
        {
            return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Idempotent reuse: if an active, unexpired Checkout Session already exists for this order, return it.
        var existing = await paymentReadRepository.GetLatestByOrderIdAsync(snapshot.OrderId, cancellationToken);
        if (existing is not null)
        {
            if (existing.PaymentMethod == Domain.Payments.Enums.PaymentMethod.CashOnDelivery)
                return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.CodStripeNotAllowed);

            if (existing.Status is Domain.Payments.Enums.PaymentStatus.Succeeded or Domain.Payments.Enums.PaymentStatus.Processing)
                return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);

            if (existing.IsSessionActive(now))
            {
                logger.LogInformation(
                    "Reusing active checkout session for order {OrderId}. PaymentId={PaymentId}, SessionId={SessionId}",
                    snapshot.OrderId, existing.Id.Value, existing.ExternalSessionId);

                return Result<InitiatedCheckoutPaymentDto>.Success(ToDto(existing));
            }
        }

        // Step 1: Create local Pending Payment record atomically before calling Stripe.
        var paymentId = PaymentId.New();
        var createResult = await executor.ExecuteAsync(ct =>
        {
            var createdAt = timeProvider.GetUtcNow().UtcDateTime;
            var payment = Payment.Create(
                paymentId,
                snapshot.OrderId,
                snapshot.OrderNumber,
                snapshot.CustomerId,
                paymentGateway.ProviderName,
                totalAmount,
                createdAt);

            paymentRepository.Add(payment);
            return Task.FromResult(Result<PaymentId>.Success(payment.Id));
        }, cancellationToken);

        if (!createResult.IsSuccess)
        {
            // A concurrent request won the unique active-payment index for this order; reuse its session idempotently.
            if (createResult.Errors.Any(e => e.Code == PaymentsErrors.ActivePaymentAlreadyExists.Code))
            {
                var concurrent = await paymentReadRepository.GetLatestByOrderIdAsync(snapshot.OrderId, cancellationToken);
                if (concurrent is not null && concurrent.IsSessionActive(timeProvider.GetUtcNow().UtcDateTime))
                {
                    logger.LogInformation(
                        "Resolved concurrent checkout initiation by reusing winning active session for order {OrderId}. PaymentId={PaymentId}, SessionId={SessionId}",
                        snapshot.OrderId, concurrent.Id.Value, concurrent.ExternalSessionId);
                    return Result<InitiatedCheckoutPaymentDto>.Success(ToDto(concurrent));
                }

                return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.ConcurrentModification);
            }

            return Result<InitiatedCheckoutPaymentDto>.Failure(createResult.Errors);
        }

        // Step 2: Create Stripe Checkout Session OUTSIDE any DB transaction with deterministic idempotency key.
        // Anchor to OrderId + callerIdempotencyKey (when provided) so retries cannot create duplicate Stripe sessions.
        var lineItems = CheckoutLineItemBuilder.Build(snapshot);
        var providerIdempotencyKey = string.IsNullOrWhiteSpace(callerIdempotencyKey)
            ? $"checkout-session-{snapshot.OrderId:N}-{paymentId.Value:N}"
            : $"checkout-session-{snapshot.OrderId:N}-{callerIdempotencyKey.Trim()}";
        if (providerIdempotencyKey.Length > 255)
            providerIdempotencyKey = providerIdempotencyKey[..255];

        Result<CheckoutSessionResult> sessionResult;
        try
        {
            sessionResult = await paymentGateway.CreateCheckoutSessionAsync(
                new CreateCheckoutSessionRequest(
                    paymentId.Value,
                    snapshot.OrderId,
                    snapshot.OrderNumber,
                    snapshot.CustomerId,
                    totalAmount,
                    lineItems,
                    providerIdempotencyKey,
                    snapshot.CustomerEmail,
                    snapshot.ReservationExpiresAtUtc),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "Payment gateway threw an exception while creating checkout session for order {OrderId}, payment {PaymentId}.",
                snapshot.OrderId, paymentId.Value);
            sessionResult = Result<CheckoutSessionResult>.Failure(PaymentsErrors.GatewayUnavailable);
        }

        if (!sessionResult.IsSuccess)
        {
            var failureReason = string.Join("; ", sessionResult.Errors.Select(e => e.Message));
            logger.LogWarning(
                "Checkout session creation failed for order {OrderId}, payment {PaymentId}. ErrorCodes={ErrorCodes}",
                snapshot.OrderId, paymentId.Value, string.Join(",", sessionResult.Errors.Select(e => e.Code)));

            await MarkFailedBestEffortAsync(paymentId, "session_creation_failed", failureReason);
            return Result<InitiatedCheckoutPaymentDto>.Failure(sessionResult.Errors);
        }

        var session = sessionResult.Value;

        // Step 3: Persist Stripe Session ID and Checkout URL on the local Payment record.
        var attachResult = await executor.ExecuteAsync(async ct =>
        {
            var payment = await paymentRepository.GetByIdForUpdateAsync(paymentId, ct);
            if (payment is null)
                return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

            payment.AttachCheckoutSession(
                session.SessionId,
                session.CheckoutUrl,
                session.ExpiresAtUtc,
                session.PaymentIntentId,
                timeProvider.GetUtcNow().UtcDateTime);

            return Result<InitiatedCheckoutPaymentDto>.Success(ToDto(payment));
        }, cancellationToken);

        if (!attachResult.IsSuccess)
        {
            logger.LogWarning(
                "Failed to attach checkout session {SessionId} to payment {PaymentId}; expiring provider session.",
                session.SessionId, paymentId.Value);
            await ExpireSessionBestEffortAsync(session.SessionId);
            await MarkFailedBestEffortAsync(paymentId, "session_attach_failed", "Failed to persist checkout session details.");
            return attachResult;
        }

        logger.LogInformation(
            "Checkout payment initiated. PaymentId={PaymentId}, OrderId={OrderId}, Provider={Provider}, SessionId={SessionId}, Amount={Amount}, Currency={Currency}",
            paymentId.Value, snapshot.OrderId, session.Provider, session.SessionId, totalAmount.Amount, totalAmount.Currency.Code);

        return attachResult;
    }

    private async Task MarkFailedBestEffortAsync(PaymentId paymentId, string code, string reason)
    {
        try
        {
            await executor.ExecuteAsync(async ct =>
            {
                var payment = await paymentRepository.GetByIdForUpdateAsync(paymentId, ct);
                if (payment is null)
                    return Result<bool>.Success(false);

                payment.MarkFailed(code, reason, null, timeProvider.GetUtcNow().UtcDateTime);
                return Result<bool>.Success(true);
            }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to mark payment {PaymentId} as Failed during compensation.", paymentId.Value);
        }
    }

    private async Task ExpireSessionBestEffortAsync(string sessionId)
    {
        try
        {
            await paymentGateway.ExpireCheckoutSessionAsync(sessionId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to expire checkout session {SessionId} during compensation.", sessionId);
        }
    }

    private static InitiatedCheckoutPaymentDto ToDto(Payment payment) => new(
        payment.Id.Value,
        payment.OrderId,
        payment.Provider,
        payment.PaymentReference,
        payment.ExternalSessionId!,
        payment.CheckoutUrl!,
        payment.ExternalPaymentIntentId,
        payment.Status.ToString().ToLowerInvariant(),
        payment.Amount.Amount,
        payment.Currency.Code,
        payment.ExpiresAt,
        payment.PaymentMethod);
}

internal sealed class InitiateCheckoutPaymentForOrderCommandHandler(
    IOrderPaymentInfoProvider orderInfoProvider,
    InitiateCheckoutPaymentCoordinator coordinator)
    : IRequestHandler<InitiateCheckoutPaymentForOrderCommand, Result<InitiatedCheckoutPaymentDto>>
{
    public async Task<Result<InitiatedCheckoutPaymentDto>> Handle(
        InitiateCheckoutPaymentForOrderCommand request, CancellationToken cancellationToken)
    {
        var snapshot = await orderInfoProvider.GetOrderForPaymentAsync(
            request.OrderId, request.ActorUserId, request.IsAdmin, cancellationToken);

        if (snapshot is null)
            return Result<InitiatedCheckoutPaymentDto>.Failure(PaymentsErrors.OrderNotFound);

        return await coordinator.InitiateAsync(snapshot, request.IdempotencyKey, cancellationToken);
    }
}

internal sealed class InitiateCheckoutPaymentFromSnapshotCommandHandler(
    InitiateCheckoutPaymentCoordinator coordinator)
    : IRequestHandler<InitiateCheckoutPaymentFromSnapshotCommand, Result<InitiatedCheckoutPaymentDto>>
{
    public Task<Result<InitiatedCheckoutPaymentDto>> Handle(
        InitiateCheckoutPaymentFromSnapshotCommand request, CancellationToken cancellationToken) =>
        coordinator.InitiateAsync(request.OrderSnapshot, request.IdempotencyKey, cancellationToken);
}
