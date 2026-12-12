using FluentValidation;
using MediatR;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;

namespace NorthStar.Application.Payments.Queries;

public sealed record PaymentDto(
    Guid Id,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    PaymentStatus Status,
    decimal Amount,
    string Currency,
    string? SessionId,
    string? PaymentIntentId,
    string? RefundId,
    string? CheckoutUrl,
    string? FailureCode,
    string? FailureReason,
    int FailureCount,
    DateTime CreatedAt,
    DateTime? ExpiresAt,
    DateTime? CompletedAt,
    DateTime? FailedAt,
    DateTime? ExpiredAt,
    DateTime? CancelledAt,
    DateTime? RefundedAt,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record CheckoutSessionStatusDto(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string SessionId,
    PaymentStatus Status,
    bool IsConfirmedByWebhook,
    decimal Amount,
    string Currency,
    DateTime? CompletedAt);

public sealed record GetPaymentByOrderIdQuery(
    Guid OrderId,
    string ActorUserId,
    bool IsAdmin = false) : PaymentsRequest<PaymentDto>;

public sealed class GetPaymentByOrderIdQueryValidator : AbstractValidator<GetPaymentByOrderIdQuery>
{
    public GetPaymentByOrderIdQueryValidator()
    {
        RuleFor(q => q.OrderId).NotEmpty();
        RuleFor(q => q.ActorUserId).NotEmpty().MaximumLength(Payment.CustomerIdMaxLength);
    }
}

public sealed record GetCheckoutSessionStatusQuery(
    string SessionId,
    string ActorUserId,
    bool IsAdmin = false) : PaymentsRequest<CheckoutSessionStatusDto>;

public sealed class GetCheckoutSessionStatusQueryValidator : AbstractValidator<GetCheckoutSessionStatusQuery>
{
    public GetCheckoutSessionStatusQueryValidator()
    {
        RuleFor(q => q.SessionId).NotEmpty().MaximumLength(Payment.ExternalIdMaxLength);
        RuleFor(q => q.ActorUserId).NotEmpty().MaximumLength(Payment.CustomerIdMaxLength);
    }
}

internal static class PaymentMapper
{
    internal static PaymentDto ToDto(Payment payment) => new(
        payment.Id.Value,
        payment.OrderId,
        payment.OrderNumber,
        payment.CustomerId,
        payment.Provider,
        payment.Status,
        payment.Amount.Amount,
        payment.Currency.Code,
        payment.ExternalSessionId,
        payment.ExternalPaymentIntentId,
        payment.ExternalRefundId,
        payment.Status == PaymentStatus.Pending ? payment.CheckoutUrl : null,
        payment.FailureCode,
        payment.FailureReason,
        payment.FailureCount,
        payment.CreatedAt,
        payment.ExpiresAt,
        payment.CompletedAt,
        payment.FailedAt,
        payment.ExpiredAt,
        payment.CancelledAt,
        payment.RefundedAt,
        payment.PaymentMethod);
}

internal sealed class GetPaymentByOrderIdQueryHandler(IPaymentReadRepository readRepository)
    : IRequestHandler<GetPaymentByOrderIdQuery, Result<PaymentDto>>
{
    public async Task<Result<PaymentDto>> Handle(GetPaymentByOrderIdQuery request, CancellationToken cancellationToken)
    {
        var payment = await readRepository.GetLatestByOrderIdAsync(request.OrderId, cancellationToken);
        if (payment is null)
            return Result<PaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

        if (!request.IsAdmin && !string.Equals(payment.CustomerId, request.ActorUserId, StringComparison.Ordinal))
            return Result<PaymentDto>.Failure(PaymentsErrors.PaymentNotFound);

        return Result<PaymentDto>.Success(PaymentMapper.ToDto(payment));
    }
}

internal sealed class GetCheckoutSessionStatusQueryHandler(IPaymentReadRepository readRepository)
    : IRequestHandler<GetCheckoutSessionStatusQuery, Result<CheckoutSessionStatusDto>>
{
    public async Task<Result<CheckoutSessionStatusDto>> Handle(
        GetCheckoutSessionStatusQuery request, CancellationToken cancellationToken)
    {
        var payment = await readRepository.GetBySessionIdAsync(request.SessionId.Trim(), cancellationToken);
        if (payment is null)
            return Result<CheckoutSessionStatusDto>.Failure(PaymentsErrors.PaymentNotFound);

        if (!request.IsAdmin && !string.Equals(payment.CustomerId, request.ActorUserId, StringComparison.Ordinal))
            return Result<CheckoutSessionStatusDto>.Failure(PaymentsErrors.PaymentNotFound);

        return Result<CheckoutSessionStatusDto>.Success(new CheckoutSessionStatusDto(
            payment.Id.Value,
            payment.OrderId,
            payment.OrderNumber,
            payment.ExternalSessionId!,
            payment.Status,
            IsConfirmedByWebhook: payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded,
            payment.Amount.Amount,
            payment.Currency.Code,
            payment.CompletedAt));
    }
}
