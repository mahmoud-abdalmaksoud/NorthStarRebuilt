namespace NorthStar.Application.Payments.Contracts;

public sealed record PaymentTransactionDto(
    Guid Id,
    Guid PaymentId,
    Guid OrderId,
    string CustomerId,
    string TransactionType,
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

public sealed record RefundOperationDto(
    Guid Id,
    Guid PaymentId,
    Guid OrderId,
    string IdempotencyKey,
    decimal Amount,
    string Currency,
    string Reason,
    string Status,
    string? ProviderRefundId,
    string? ErrorCode,
    string? ErrorMessage,
    string? ActorId,
    string? TraceId,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record OrderPaymentLedgerDto(
    Guid OrderId,
    Guid? PrimaryPaymentId,
    string? Provider,
    string? Status,
    string? ExternalPaymentIntentId,
    decimal? PrimaryAmount,
    string? Currency,
    decimal ConfirmedCapturedAmount,
    decimal ConfirmedRefundedAmount,
    decimal NetConfirmedAmount,
    bool HasExceptions,
    IReadOnlyList<PaymentTransactionDto> Transactions,
    IReadOnlyList<RefundOperationDto> RefundOperations,
    string? PaymentMethod = null);

public sealed record RevenueDailyPointDto(
    string LocalDate,
    decimal GrossReceipts,
    decimal Refunds,
    decimal NetReceipts,
    int CaptureCount,
    int RefundCount);

public sealed record ConfirmedRevenueAnalyticsDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    string Currency,
    decimal ConfirmedGrossReceipts,
    decimal ConfirmedRefunds,
    decimal ConfirmedNetReceipts,
    int ConfirmedCaptureCount,
    int ConfirmedRefundCount,
    int PartialRefundCount,
    int ExternalRefundCount,
    int LateOrDuplicateCaptureCount,
    decimal ConfirmedAov,
    decimal PreviousGrossReceipts,
    decimal PreviousNetReceipts,
    IReadOnlyList<RevenueDailyPointDto> DailySeries,
    IReadOnlyList<PaymentTransactionDto> RefundTransactions,
    int OpenExceptionCount,
    DateTime? LastReconciledAtUtc,
    string ReconciliationStatus);

public sealed record CustomerSpendingDto(
    string CustomerId,
    decimal ConfirmedGrossSpend,
    decimal ConfirmedRefunds,
    decimal ConfirmedNetSpend,
    int ConfirmedPaymentCount,
    DateTime? LastPaymentAtUtc);

public sealed record PaymentExceptionItemDto(
    string Kind, // AmbiguousRefund | FailedRefund | LateCapture | DuplicateCapture | UnmatchedWebhook
    Guid? OrderId,
    Guid? PaymentId,
    string ReferenceId,
    decimal? Amount,
    string? Currency,
    string Summary,
    DateTime OccurredAtUtc);

public sealed record PaymentExceptionsSummaryDto(
    DateTimeOffset AsOfUtc,
    int TotalExceptions,
    int AmbiguousRefundCount,
    int FailedRefundCount,
    int LateOrDuplicateCaptureCount,
    int UnmatchedWebhookCount,
    DateTime? LastReconciledAtUtc,
    string ReconciliationStatus,
    IReadOnlyList<PaymentExceptionItemDto> Items);

public interface IPaymentsReportingService
{
    Task<OrderPaymentLedgerDto> GetOrderLedgerAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<ConfirmedRevenueAnalyticsDto> GetConfirmedRevenueAnalyticsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo storeTimeZone, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, CustomerSpendingDto>> GetCustomerSpendingAsync(IReadOnlyCollection<string> customerIds, CancellationToken cancellationToken = default);
    Task<PaymentExceptionsSummaryDto> GetPaymentExceptionsAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task RecordReconciliationCheckpointAsync(string provider, string status, string? notes, CancellationToken cancellationToken = default);
}
