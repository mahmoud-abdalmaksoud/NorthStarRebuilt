using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Application.Orders.Admin;

public sealed record OrderStaffActor(string ActorId, string? DisplayName, string? StaffSessionId);

public sealed record AdminOrderListFilter(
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

public sealed record AdminOrderListItemDto(
    Guid Id,
    string OrderNumber,
    string CustomerId,
    string? CustomerName,
    string? CustomerEmail,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    int ItemCount,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? ProcessingStartedAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    DateTime? RefundedAt,
    int ShipmentCount,
    int DispatchedShipmentCount,
    int DeliveredShipmentCount,
    bool HasPendingFollowUp,
    bool RequiresAttention,
    IReadOnlyList<string> AttentionReasons,
    string Version,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record ShipmentLineItemDto(
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string EffectiveSku,
    int Quantity);

public sealed record AdminOrderShipmentDto(
    Guid Id,
    Guid OrderId,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    string Status,
    string? Carrier,
    string? TrackingNumber,
    string? UntrackedReason,
    DateTime? DispatchedAtUtc,
    string? DispatchedByActorId,
    DateTime? DeliveredAtUtc,
    string? DeliveredByActorId,
    IReadOnlyList<ShipmentLineItemDto> Items,
    string Version);

public sealed record AdminOrderNoteDto(
    Guid Id,
    Guid OrderId,
    string Body,
    string AuthorActorId,
    string? AuthorDisplayName,
    DateTime CreatedAtUtc);

public sealed record AdminOrderTimelineEventDto(
    Guid Id,
    Guid OrderId,
    string EventType,
    string? FromStatus,
    string? ToStatus,
    string Summary,
    string? ActorId,
    string? ActorDisplayName,
    DateTime OccurredAtUtc);

public sealed record AdminOrderReturnItemDto(
    Guid Id,
    Guid OrderItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string EffectiveSku,
    int Quantity,
    string Condition,
    Guid? DestinationWarehouseId,
    bool Restocked,
    Guid? RestockMovementId,
    string? RestockError);

public sealed record AdminOrderReturnDto(
    Guid Id,
    Guid OrderId,
    string Reason,
    string IdempotencyKey,
    string ActorId,
    string? ActorDisplayName,
    DateTime CreatedAtUtc,
    IReadOnlyList<AdminOrderReturnItemDto> Items);

public sealed record AdminOrderFollowUpDto(
    Guid Id,
    Guid OrderId,
    string Kind,
    string Status,
    string? TargetReference,
    string? LastError,
    int AttemptCount,
    DateTime CreatedAtUtc,
    DateTime? LastAttemptedAtUtc,
    DateTime? ResolvedAtUtc);

public sealed record AdminOrderItemDetailDto(
    Guid Id,
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string ProductSku,
    string? VariantSku,
    string EffectiveSku,
    string? Size,
    string? Color,
    string? ImageUrl,
    Guid? CategoryId,
    string? CategoryName,
    decimal UnitPrice,
    int Quantity,
    int ReturnedQuantity,
    int RemainingReturnableQuantity,
    decimal LineTotal,
    string Currency);

public sealed record AdminOrderDetailDto(
    Guid Id,
    string OrderNumber,
    string CustomerId,
    string? CustomerName,
    string? CustomerEmail,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    OrderAddressDto ShippingAddress,
    OrderAddressDto? BillingAddress,
    string ShippingMethodCode,
    string ShippingMethodName,
    string? CouponCode,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal ShippingCost,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    Guid? ReservationId,
    DateTime? ReservationExpiresAt,
    string? PaymentProvider,
    string? PaymentIntentId,
    string? PaymentFailureReason,
    string? CancellationReason,
    string? RefundReason,
    string? ShippingCarrier,
    string? ShippingTrackingNumber,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime? PaidAt,
    DateTime? ProcessingStartedAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    DateTime? RefundedAt,
    string Version,
    bool RequiresAttention,
    IReadOnlyList<string> AttentionReasons,
    IReadOnlyList<string> PermittedActions,
    IReadOnlyList<AdminOrderItemDetailDto> Items,
    IReadOnlyList<AdminOrderShipmentDto> Shipments,
    IReadOnlyList<AdminOrderNoteDto> Notes,
    IReadOnlyList<AdminOrderTimelineEventDto> Timeline,
    IReadOnlyList<AdminOrderReturnDto> Returns,
    IReadOnlyList<AdminOrderFollowUpDto> PendingFollowUps,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record DispatchShipmentInput(
    string? Carrier,
    string? TrackingNumber,
    string? UntrackedReason,
    string? ExpectedVersion);

public sealed record RecordOrderReturnLineInput(
    Guid OrderItemId,
    int Quantity,
    string Condition,
    Guid? DestinationWarehouseId);

public sealed record RecordOrderReturnInput(
    string Reason,
    string IdempotencyKey,
    IReadOnlyList<RecordOrderReturnLineInput> Items);

public sealed record OrderAttentionSummaryDto(
    DateTimeOffset AsOfUtc,
    int TotalOrders,
    int PendingPaymentOrders,
    int TotalRequiringAttention,
    int PaidReadyToProcessCount,
    int PaidOverdueCount,
    int ProcessingOverdueCount,
    int ShippedOverdueCount,
    int PendingFollowUpsCount,
    int RecentPaymentFailedCount,
    IReadOnlyList<AdminOrderListItemDto> AttentionOrders,
    IReadOnlyList<AdminOrderListItemDto> RecentOrders);

public sealed record OrdersDailyPointDto(
    string LocalDate,
    int OrderCount,
    int PaidOrderCount,
    decimal BookedGrossRevenue);

public sealed record ProductSalesMetricDto(
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid? CategoryId,
    string CategoryName,
    int UnitsSold,
    int OrderCount,
    decimal BookedRevenue,
    int PreviousUnitsSold,
    decimal PreviousBookedRevenue);

public sealed record CategorySalesMetricDto(
    Guid? CategoryId,
    string CategoryName,
    bool IsUnknownCategory,
    int UnitsSold,
    int OrderCount,
    decimal BookedRevenue);

public sealed record OrdersPeriodAnalyticsDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int TotalOrders,
    int PaidOrFulfilledOrders,
    int PendingOrders,
    int CancelledOrders,
    int RefundedOrders,
    int PaymentFailedOrders,
    decimal BookedGrossRevenue,
    IReadOnlyDictionary<string, int> StatusBreakdown,
    IReadOnlyList<OrdersDailyPointDto> DailySeries,
    IReadOnlyList<ProductSalesMetricDto> TopProducts,
    IReadOnlyList<ProductSalesMetricDto> DecliningProducts,
    IReadOnlyList<CategorySalesMetricDto> TopCategories,
    IReadOnlyDictionary<Guid, int> UnitsSoldByProductId,
    int UnassignedCategoryLineCount,
    bool HasPreviousPeriodHistory);

public sealed record CustomerOrderMetricsDto(
    string CustomerId,
    int TotalOrderCount,
    int PaidOrderCount,
    decimal BookedSpend,
    DateTime? LastOrderAtUtc);

public interface IAdminOrdersService
{
    Task<OrdersPagedResult<AdminOrderListItemDto>> ListAsync(AdminOrderListFilter filter, CancellationToken cancellationToken = default);
    Task<AdminOrderDetailDto?> GetDetailAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> ProcessOrderAsync(Guid orderId, string? expectedVersion, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> DispatchShipmentAsync(Guid orderId, Guid shipmentId, DispatchShipmentInput input, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> DeliverShipmentAsync(Guid orderId, Guid shipmentId, string? expectedVersion, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> ShipOrderLegacyAsync(Guid orderId, string? carrier, string? trackingNumber, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> DeliverOrderLegacyAsync(Guid orderId, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> CancelPendingOrderAsync(Guid orderId, string reason, string? expectedVersion, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> ConfirmCashOnDeliveryPaymentAsync(Guid orderId, string? notes, string? expectedVersion, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderDetailDto>> RetryFollowUpAsync(Guid orderId, Guid followUpId, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderNoteDto>> AddNoteAsync(Guid orderId, string body, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task<Result<AdminOrderReturnDto>> RecordReturnAsync(Guid orderId, RecordOrderReturnInput input, OrderStaffActor actor, CancellationToken cancellationToken = default);
    Task RecordRefundTimelineAsync(Guid orderId, string reason, OrderStaffActor actor, CancellationToken cancellationToken = default);
}

public interface IOrdersReportingService
{
    Task<OrderAttentionSummaryDto> GetAttentionSummaryAsync(int attentionLimit = 10, int recentLimit = 8, CancellationToken cancellationToken = default);
    Task<OrdersPeriodAnalyticsDto> GetPeriodAnalyticsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo storeTimeZone, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, CustomerOrderMetricsDto>> GetCustomerMetricsAsync(IReadOnlyCollection<string> customerIds, CancellationToken cancellationToken = default);
    Task<OrdersPagedResult<AdminOrderListItemDto>> ListForCustomerAsync(string customerId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default);
}
