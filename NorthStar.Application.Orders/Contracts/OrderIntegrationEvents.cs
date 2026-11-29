using MediatR;

namespace NorthStar.Application.Orders.Contracts;

public sealed record OrderCreatedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    decimal TotalAmount,
    string Currency,
    DateTime OccurredAt) : INotification;

public sealed record OrderPaidIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string PaymentIntentId,
    decimal TotalAmount,
    string Currency,
    DateTime OccurredAt) : INotification;

public sealed record OrderPaymentFailedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    string Reason,
    DateTime OccurredAt) : INotification;

public sealed record OrderProcessingStartedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    DateTime OccurredAt) : INotification;

public sealed record OrderShippedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string? Carrier,
    string? TrackingNumber,
    DateTime OccurredAt) : INotification;

public sealed record OrderDeliveredIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    DateTime OccurredAt) : INotification;

public sealed record OrderCancelledIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    Guid? ReservationId,
    string Reason,
    DateTime OccurredAt) : INotification;

public sealed record OrderRefundedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    decimal RefundedAmount,
    string Currency,
    string Reason,
    DateTime OccurredAt) : INotification;
