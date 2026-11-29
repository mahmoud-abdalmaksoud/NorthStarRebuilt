using NorthStar.Domain.Orders.Common;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Domain.Orders.Events;

public sealed record OrderCreatedDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    CustomerId CustomerId,
    Money TotalAmount,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderPaidDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    CustomerId CustomerId,
    string PaymentIntentId,
    Money TotalAmount,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderPaymentFailedDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    CustomerId CustomerId,
    string Reason,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderProcessingStartedDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderShippedDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    string? Carrier,
    string? TrackingNumber,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderDeliveredDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderCancelledDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    CustomerId CustomerId,
    Guid? ReservationId,
    string Reason,
    DateTime OccurredAt) : IOrderDomainEvent;

public sealed record OrderRefundedDomainEvent(
    OrderId OrderId,
    OrderNumber OrderNumber,
    CustomerId CustomerId,
    Money RefundedAmount,
    string Reason,
    DateTime OccurredAt) : IOrderDomainEvent;
