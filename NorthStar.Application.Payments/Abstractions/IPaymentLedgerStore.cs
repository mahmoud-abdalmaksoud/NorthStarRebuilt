namespace NorthStar.Application.Payments.Abstractions;

public sealed record PaymentTransactionWrite(
    Guid PaymentId,
    Guid OrderId,
    string CustomerId,
    string TransactionType, // Capture | Refund | LateCapture | DuplicateCapture
    bool IsPrimaryPayment,
    string Provider,
    string ProviderTransactionId,
    decimal Amount,
    string Currency,
    bool IsPartialRefund,
    bool IsExternallyInitiated,
    bool IsLiveMode,
    string? Reason,
    DateTime ProviderOccurredAtUtc,
    DateTime RecordedAtUtc);

public sealed record RefundOperationState(
    Guid Id,
    Guid PaymentId,
    Guid OrderId,
    string IdempotencyKey,
    decimal Amount,
    string Currency,
    string Reason,
    string Status, // Pending | Succeeded | Failed | Ambiguous
    string? ProviderRefundId,
    string? ErrorCode,
    string? ErrorMessage,
    string? ActorId,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public interface IPaymentLedgerStore
{
    void StageTransaction(PaymentTransactionWrite record);
    Task<bool> TransactionExistsAsync(string providerTransactionId, CancellationToken cancellationToken = default);
    Task<bool> HasLocalRefundOperationForRefundIdAsync(string providerRefundId, CancellationToken cancellationToken = default);
    Task<RefundOperationState?> GetRefundOperationByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);
    Task<RefundOperationState> CreatePendingRefundOperationAsync(
        Guid paymentId,
        Guid orderId,
        string idempotencyKey,
        decimal amount,
        string currency,
        string reason,
        string? actorId,
        string? traceId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);
    Task UpdateRefundOperationAsync(
        Guid operationId,
        string status,
        string? providerRefundId,
        string? errorCode,
        string? errorMessage,
        DateTime utcNow,
        CancellationToken cancellationToken = default);
}
