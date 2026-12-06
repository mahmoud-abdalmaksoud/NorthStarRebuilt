using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Abstractions;

public interface IPaymentRepository
{
    void Add(Payment payment);
    Task<Payment?> GetByIdForUpdateAsync(PaymentId id, CancellationToken cancellationToken);
    Task<Payment?> GetBySessionIdForUpdateAsync(string sessionId, CancellationToken cancellationToken);
    Task<Payment?> GetByPaymentIntentIdForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken);
    Task<Payment?> GetLatestByOrderIdForUpdateAsync(Guid orderId, CancellationToken cancellationToken);
}

public interface IPaymentReadRepository
{
    Task<Payment?> GetByIdAsync(PaymentId id, CancellationToken cancellationToken);
    Task<Payment?> GetBySessionIdAsync(string sessionId, CancellationToken cancellationToken);
    Task<Payment?> GetLatestByOrderIdAsync(Guid orderId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Payment>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken);
}

public interface IProcessedWebhookEventStore
{
    Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken);

    void Stage(
        string provider,
        string providerEventId,
        string eventType,
        Guid? paymentId,
        Guid? orderId,
        string outcome,
        DateTime processedAtUtc);

    Task<bool> TryRecordAsync(
        string provider,
        string providerEventId,
        string eventType,
        Guid? paymentId,
        Guid? orderId,
        string outcome,
        DateTime processedAtUtc,
        CancellationToken cancellationToken);
}

public enum PaymentsUniqueConstraintKind
{
    Unknown = 0,
    ExternalSessionId = 1,
    ProcessedWebhookEvent = 2,
    ActiveOrderPayment = 3
}

public sealed class PaymentsConcurrencyConflictException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class PaymentsUniqueConstraintException(
    PaymentsUniqueConstraintKind kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public PaymentsUniqueConstraintKind Kind { get; } = kind;
}

public interface IPaymentsUnitOfWork
{
    Task BeginAsync(CancellationToken cancellationToken);
    Task CommitAsync(CancellationToken cancellationToken);
    Task RollbackAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Optional post-commit trigger so webhook-driven integration events reach Orders immediately
/// while retaining the transactional outbox background processor as durable fallback.
/// </summary>
public interface IPaymentsOutboxTrigger
{
    Task FlushBestEffortAsync(CancellationToken cancellationToken);
}
