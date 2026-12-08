namespace NorthStar.Persistence.Payments.Entities;

public sealed class PaymentTransaction
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public string CustomerId { get; set; } = string.Empty;
    public string TransactionType { get; set; } = string.Empty; // Capture | Refund | LateCapture | DuplicateCapture
    public bool IsPrimaryPayment { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderTransactionId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public bool IsPartialRefund { get; set; }
    public bool IsExternallyInitiated { get; set; }
    public bool IsLiveMode { get; set; }
    public string? Reason { get; set; }
    public DateTime ProviderOccurredAtUtc { get; set; }
    public DateTime RecordedAtUtc { get; set; }
}

public sealed class RefundOperation
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending"; // Pending | Succeeded | Failed | Ambiguous
    public string? ProviderRefundId { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ActorId { get; set; }
    public string? TraceId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class ReconciliationCheckpoint
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public DateTime LastReconciledAtUtc { get; set; }
    public string? Cursor { get; set; }
    public string Status { get; set; } = "Healthy";
    public string? Notes { get; set; }
}
