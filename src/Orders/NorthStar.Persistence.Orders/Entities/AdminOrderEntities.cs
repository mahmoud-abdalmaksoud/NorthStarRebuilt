namespace NorthStar.Persistence.Orders.Entities;

public sealed class OrderShipment
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending"; // Pending | Dispatched | Delivered
    public string? Carrier { get; set; }
    public string? TrackingNumber { get; set; }
    public string? UntrackedReason { get; set; }
    public string ItemsJson { get; set; } = "[]";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public string? DispatchedByActorId { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
    public string? DeliveredByActorId { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class OrderNote
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Body { get; set; } = string.Empty;
    public string AuthorActorId { get; set; } = string.Empty;
    public string? AuthorDisplayName { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class OrderTimelineEvent
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? ActorId { get; set; }
    public string? ActorDisplayName { get; set; }
    public DateTime OccurredAtUtc { get; set; }
}

public sealed class OrderReturn
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string? ActorDisplayName { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public List<OrderReturnItem> Items { get; set; } = [];
}

public sealed class OrderReturnItem
{
    public Guid Id { get; set; }
    public Guid OrderReturnId { get; set; }
    public Guid OrderItemId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? ProductVariantId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string EffectiveSku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string Condition { get; set; } = string.Empty; // Sellable | Damaged | Defective | Opened
    public Guid? DestinationWarehouseId { get; set; }
    public bool Restocked { get; set; }
    public Guid? RestockMovementId { get; set; }
    public string? RestockError { get; set; }
}

public sealed class OrderPendingFollowUp
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Kind { get; set; } = string.Empty; // ReleaseReservation | CancelPaymentIntent
    public string Status { get; set; } = "Pending"; // Pending | Succeeded | Failed
    public string? TargetReference { get; set; }
    public string? LastError { get; set; }
    public int AttemptCount { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastAttemptedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}
