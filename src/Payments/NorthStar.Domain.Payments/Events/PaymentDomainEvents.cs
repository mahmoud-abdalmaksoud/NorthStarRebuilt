using NorthStar.Domain.Payments.Common;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Domain.Payments.Events;

public sealed record PaymentInitiatedDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    Money Amount,
    DateTime OccurredAt) : IPaymentDomainEvent;

public sealed record PaymentSucceededDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string PaymentReference,
    string? ExternalSessionId,
    string? ExternalPaymentIntentId,
    Money Amount,
    DateTime OccurredAt) : IPaymentDomainEvent;

public sealed record PaymentFailedDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    string? ExternalPaymentIntentId,
    string? FailureCode,
    string Reason,
    DateTime OccurredAt) : IPaymentDomainEvent;

public sealed record PaymentExpiredDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    DateTime OccurredAt) : IPaymentDomainEvent;

public sealed record PaymentCancelledDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalSessionId,
    string Reason,
    DateTime OccurredAt) : IPaymentDomainEvent;

public sealed record PaymentRefundedDomainEvent(
    PaymentId PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Provider,
    string? ExternalPaymentIntentId,
    string ExternalRefundId,
    Money Amount,
    string Reason,
    DateTime OccurredAt) : IPaymentDomainEvent;
