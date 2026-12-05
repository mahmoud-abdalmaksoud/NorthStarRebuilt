using System.Text.Json;
using MediatR;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments.Common;
using NorthStar.Domain.Payments.Events;

namespace NorthStar.Persistence.Payments.Outbox;

public static class PaymentOutboxMapper
{
    public static PaymentOutboxMessage? ToOutboxMessage(IPaymentDomainEvent domainEvent)
    {
        (string EventType, object Payload)? mapped = domainEvent switch
        {
            PaymentInitiatedDomainEvent e => (nameof(PaymentInitiatedIntegrationEvent),
                new PaymentInitiatedIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.Amount.Amount, e.Amount.Currency.Code, e.OccurredAt)),

            PaymentSucceededDomainEvent e => (nameof(PaymentSucceededIntegrationEvent),
                new PaymentSucceededIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.PaymentReference, e.ExternalSessionId, e.ExternalPaymentIntentId,
                    e.Amount.Amount, e.Amount.Currency.Code, e.OccurredAt)),

            PaymentFailedDomainEvent e => (nameof(PaymentFailedIntegrationEvent),
                new PaymentFailedIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.ExternalSessionId, e.ExternalPaymentIntentId,
                    e.FailureCode, e.Reason, e.OccurredAt)),

            PaymentExpiredDomainEvent e => (nameof(PaymentExpiredIntegrationEvent),
                new PaymentExpiredIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.ExternalSessionId, e.OccurredAt)),

            PaymentCancelledDomainEvent e => (nameof(PaymentCancelledIntegrationEvent),
                new PaymentCancelledIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.ExternalSessionId, e.Reason, e.OccurredAt)),

            PaymentRefundedDomainEvent e => (nameof(PaymentRefundedIntegrationEvent),
                new PaymentRefundedIntegrationEvent(
                    e.PaymentId.Value, e.OrderId, e.OrderNumber, e.CustomerId,
                    e.Provider, e.ExternalPaymentIntentId, e.ExternalRefundId,
                    e.Amount.Amount, e.Amount.Currency.Code, e.Reason, e.OccurredAt)),

            _ => null
        };

        if (mapped is null) return null;

        var json = JsonSerializer.Serialize(mapped.Value.Payload, mapped.Value.Payload.GetType());
        return new PaymentOutboxMessage(Guid.NewGuid(), mapped.Value.EventType, json, domainEvent.OccurredAt);
    }

    public static INotification? Deserialize(PaymentOutboxMessage message) => message.EventType switch
    {
        nameof(PaymentInitiatedIntegrationEvent) => JsonSerializer.Deserialize<PaymentInitiatedIntegrationEvent>(message.Payload),
        nameof(PaymentSucceededIntegrationEvent) => JsonSerializer.Deserialize<PaymentSucceededIntegrationEvent>(message.Payload),
        nameof(PaymentFailedIntegrationEvent) => JsonSerializer.Deserialize<PaymentFailedIntegrationEvent>(message.Payload),
        nameof(PaymentExpiredIntegrationEvent) => JsonSerializer.Deserialize<PaymentExpiredIntegrationEvent>(message.Payload),
        nameof(PaymentCancelledIntegrationEvent) => JsonSerializer.Deserialize<PaymentCancelledIntegrationEvent>(message.Payload),
        nameof(PaymentRefundedIntegrationEvent) => JsonSerializer.Deserialize<PaymentRefundedIntegrationEvent>(message.Payload),
        _ => null
    };
}
