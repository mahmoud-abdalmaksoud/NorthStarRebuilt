using MediatR;

namespace NorthStar.Application.Payments.Contracts;

public sealed record PaymentInitiatedIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    decimal Amount,
    string Currency,
    DateTime OccurredAt) : INotification;

public sealed record PaymentSucceededIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string PaymentReference,
    string? ExternalSessionId,
    string? ExternalPaymentIntentId,
    decimal Amount,
    string Currency,
    DateTime OccurredAt) : INotification;

public sealed record PaymentFailedIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    string? ExternalPaymentIntentId,
    string? FailureCode,
    string Reason,
    DateTime OccurredAt) : INotification;

public sealed record PaymentExpiredIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    DateTime OccurredAt) : INotification;

public sealed record PaymentCancelledIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    string Reason,
    DateTime OccurredAt) : INotification;

public sealed record PaymentRefundedIntegrationEvent(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalPaymentIntentId,
    string ExternalRefundId,
    decimal Amount,
    string Currency,
    string Reason,
    DateTime OccurredAt) : INotification;
