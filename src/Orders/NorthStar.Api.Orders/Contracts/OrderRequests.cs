using System.ComponentModel.DataAnnotations;
using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Api.Orders.Contracts;

public sealed record CancelOrderRequest([Required, MaxLength(500)] string Reason);

public sealed record ShipOrderRequest([MaxLength(100)] string? Carrier, [MaxLength(128)] string? TrackingNumber);

public sealed record RefundOrderRequest([Required, MaxLength(500)] string Reason);

public sealed record ConfirmCodPaymentRequest([MaxLength(500)] string? Notes = null);

public sealed record AdminOrderSearchRequest(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    string? CustomerQuery = null,
    string? CustomerId = null,
    OrderStatus? Status = null,
    PaymentStatus? PaymentStatus = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    decimal? MinTotal = null,
    decimal? MaxTotal = null,
    bool AttentionOnly = false,
    string? AttentionReason = null,
    string? SortBy = "createdAt",
    bool SortDesc = true,
    PaymentMethod? PaymentMethod = null);

public sealed record DispatchShipmentRequest(
    [MaxLength(100)] string? Carrier = null,
    [MaxLength(128)] string? TrackingNumber = null,
    [MaxLength(300)] string? UntrackedReason = null);

public sealed record AddOrderNoteRequest([Required, MaxLength(2000)] string Body);

public sealed record RecordReturnLineRequest(
    Guid OrderItemId,
    int Quantity,
    [Required, MaxLength(32)] string Condition,
    Guid? DestinationWarehouseId = null);

public sealed record RecordOrderReturnRequest(
    [Required, MaxLength(500)] string Reason,
    IReadOnlyList<RecordReturnLineRequest> Items,
    [MaxLength(128)] string? IdempotencyKey = null);
