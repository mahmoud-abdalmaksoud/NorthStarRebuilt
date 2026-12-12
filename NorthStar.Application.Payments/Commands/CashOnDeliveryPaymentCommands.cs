using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Commands;

/// <summary>
/// Creates (or idempotently reuses) a Pending Cash on Delivery Payment record in the Payments module
/// without contacting any online payment gateway (such as Stripe).
/// </summary>
public sealed record CreateCashOnDeliveryPaymentCommand(
    OrderPaymentSnapshot OrderSnapshot,
    string IdempotencyKey) : PaymentsRequest<CashOnDeliveryPaymentDto>;

public sealed class CreateCashOnDeliveryPaymentCommandValidator
    : AbstractValidator<CreateCashOnDeliveryPaymentCommand>
{
    public CreateCashOnDeliveryPaymentCommandValidator()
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

internal sealed class CreateCashOnDeliveryPaymentCommandHandler(
    IPaymentRepository paymentRepository,
    IPaymentReadRepository paymentReadRepository,
    PaymentsCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<CreateCashOnDeliveryPaymentCommandHandler> logger)
    : IRequestHandler<CreateCashOnDeliveryPaymentCommand, Result<CashOnDeliveryPaymentDto>>
{
    public async Task<Result<CashOnDeliveryPaymentDto>> Handle(
        CreateCashOnDeliveryPaymentCommand request,
        CancellationToken cancellationToken)
    {
        var snapshot = request.OrderSnapshot;
        if (!snapshot.IsPayable)
            return Result<CashOnDeliveryPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);

        Money totalAmount;
        try
        {
            var currency = Currency.From(snapshot.Currency);
            totalAmount = Money.From(snapshot.TotalAmount, currency);
            if (totalAmount.Amount <= 0m)
                return Result<CashOnDeliveryPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);
        }
        catch (ArgumentException)
        {
            return Result<CashOnDeliveryPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);
        }

        // Idempotent reuse if a pending COD payment already exists for this order.
        var existing = await paymentReadRepository.GetLatestByOrderIdAsync(snapshot.OrderId, cancellationToken);
        if (existing is not null)
        {
            if (existing.PaymentMethod == PaymentMethod.CashOnDelivery && existing.Status == PaymentStatus.Pending)
                return Result<CashOnDeliveryPaymentDto>.Success(ToDto(existing));

            return Result<CashOnDeliveryPaymentDto>.Failure(PaymentsErrors.OrderNotPayable);
        }

        var paymentId = PaymentId.New();
        var createResult = await executor.ExecuteAsync(ct =>
        {
            var createdAt = timeProvider.GetUtcNow().UtcDateTime;
            var payment = Payment.Create(
                paymentId,
                snapshot.OrderId,
                snapshot.OrderNumber,
                snapshot.CustomerId,
                Payment.CashOnDeliveryProvider,
                totalAmount,
                createdAt,
                PaymentMethod.CashOnDelivery);

            paymentRepository.Add(payment);
            return Task.FromResult(Result<CashOnDeliveryPaymentDto>.Success(ToDto(payment)));
        }, cancellationToken);

        if (!createResult.IsSuccess)
        {
            if (createResult.Errors.Any(e => e.Code == PaymentsErrors.ActivePaymentAlreadyExists.Code))
            {
                var concurrent = await paymentReadRepository.GetLatestByOrderIdAsync(snapshot.OrderId, cancellationToken);
                if (concurrent is not null &&
                    concurrent.PaymentMethod == PaymentMethod.CashOnDelivery &&
                    concurrent.Status == PaymentStatus.Pending)
                {
                    return Result<CashOnDeliveryPaymentDto>.Success(ToDto(concurrent));
                }

                return Result<CashOnDeliveryPaymentDto>.Failure(PaymentsErrors.ConcurrentModification);
            }

            return createResult;
        }

        logger.LogInformation(
            "Cash on Delivery payment initialized. PaymentId={PaymentId}, OrderId={OrderId}, Amount={Amount}, Currency={Currency}",
            paymentId.Value, snapshot.OrderId, totalAmount.Amount, totalAmount.Currency.Code);

        return createResult;
    }

    private static CashOnDeliveryPaymentDto ToDto(Payment payment) => new(
        payment.Id.Value,
        payment.OrderId,
        payment.Provider,
        payment.PaymentMethod,
        payment.PaymentReference,
        payment.Status.ToString().ToLowerInvariant(),
        payment.Amount.Amount,
        payment.Currency.Code);
}

/// <summary>
/// Confirms that cash was collected on delivery for a Cash on Delivery payment.
/// Marks the Payment as Succeeded and records a Capture entry in the payment ledger.
/// </summary>
public sealed record ConfirmCashOnDeliveryPaymentCommand(
    Guid OrderId,
    decimal Amount,
    string Currency,
    string ActorId,
    string? Notes = null) : PaymentsRequest<ConfirmedCashOnDeliveryPaymentDto>;

public sealed class ConfirmCashOnDeliveryPaymentCommandValidator
    : AbstractValidator<ConfirmCashOnDeliveryPaymentCommand>
{
    public ConfirmCashOnDeliveryPaymentCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Amount).GreaterThan(0m);
        RuleFor(c => c.Currency).NotEmpty().Length(Currency.CodeLength);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(Payment.CustomerIdMaxLength);
        RuleFor(c => c.Notes).MaximumLength(Payment.ReasonMaxLength).When(c => !string.IsNullOrWhiteSpace(c.Notes));
    }
}

internal sealed class ConfirmCashOnDeliveryPaymentCommandHandler(
    IPaymentRepository paymentRepository,
    PaymentsCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<ConfirmCashOnDeliveryPaymentCommandHandler> logger,
    IPaymentsOutboxTrigger? outboxTrigger = null,
    IPaymentLedgerStore? ledgerStore = null)
    : IRequestHandler<ConfirmCashOnDeliveryPaymentCommand, Result<ConfirmedCashOnDeliveryPaymentDto>>
{
    public async Task<Result<ConfirmedCashOnDeliveryPaymentDto>> Handle(
        ConfirmCashOnDeliveryPaymentCommand request,
        CancellationToken cancellationToken)
    {
        Money collectedMoney;
        try
        {
            collectedMoney = Money.From(request.Amount, Currency.From(request.Currency));
        }
        catch (ArgumentException)
        {
            return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.PaymentAmountMismatch);
        }

        var result = await executor.ExecuteAsync(async ct =>
        {
            var payment = await paymentRepository.GetLatestByOrderIdForUpdateAsync(request.OrderId, ct);
            if (payment is null)
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

            if (payment.PaymentMethod != PaymentMethod.CashOnDelivery)
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.CodPaymentRequired);

            if (payment.Status == PaymentStatus.Succeeded)
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.PaymentAlreadyConfirmed);

            if (payment.Status != PaymentStatus.Pending)
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.InvalidStatusTransition);

            if (!payment.MatchesPayableAmount(collectedMoney))
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.PaymentAmountMismatch);

            var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
            var paymentRef = $"cod-{payment.Id.Value:N}";
            var transitioned = payment.MarkSucceeded(paymentRef, collectedMoney, nowUtc);
            if (!transitioned)
                return Result<ConfirmedCashOnDeliveryPaymentDto>.Failure(PaymentsErrors.PaymentAlreadyConfirmed);

            if (ledgerStore is not null)
            {
                var captureTxId = $"cod-cap-{payment.Id.Value:N}";
                if (!await ledgerStore.TransactionExistsAsync(captureTxId, ct))
                {
                    var noteText = string.IsNullOrWhiteSpace(request.Notes)
                        ? $"Cash on delivery collected (confirmed by {request.ActorId})."
                        : $"Cash on delivery collected (confirmed by {request.ActorId}): {request.Notes.Trim()}";
                    if (noteText.Length > Payment.ReasonMaxLength)
                        noteText = noteText[..Payment.ReasonMaxLength];

                    ledgerStore.StageTransaction(new PaymentTransactionWrite(
                        payment.Id.Value,
                        payment.OrderId,
                        payment.CustomerId,
                        TransactionType: "Capture",
                        IsPrimaryPayment: true,
                        Provider: payment.Provider,
                        ProviderTransactionId: captureTxId,
                        Amount: collectedMoney.Amount,
                        Currency: collectedMoney.Currency.Code,
                        IsPartialRefund: false,
                        IsExternallyInitiated: false,
                        IsLiveMode: false,
                        Reason: noteText,
                        ProviderOccurredAtUtc: nowUtc,
                        RecordedAtUtc: nowUtc));
                }
            }

            return Result<ConfirmedCashOnDeliveryPaymentDto>.Success(new ConfirmedCashOnDeliveryPaymentDto(
                payment.Id.Value,
                payment.OrderId,
                payment.Provider,
                payment.PaymentMethod,
                payment.PaymentReference,
                payment.Status.ToString().ToLowerInvariant(),
                payment.Amount.Amount,
                payment.Currency.Code,
                payment.CompletedAt!.Value));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            if (outboxTrigger is not null)
                await outboxTrigger.FlushBestEffortAsync(cancellationToken);

            logger.LogInformation(
                "Cash on Delivery payment confirmed. PaymentId={PaymentId}, OrderId={OrderId}, Amount={Amount}, Currency={Currency}, ActorId={ActorId}",
                result.Value.PaymentId, result.Value.OrderId, result.Value.Amount, result.Value.Currency, request.ActorId);
        }

        return result;
    }
}
