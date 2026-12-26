using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class AdminOrdersService(
    OrdersDbContext db,
    OrdersOptions options,
    IInventoryReservationService inventoryReservations,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    IInventoryReturnService? inventoryReturns = null,
    ICustomerDirectoryService? customerDirectory = null,
    IAuditWriter? auditWriter = null,
    IPaymentsService? paymentsService = null) : IAdminOrdersService, IOrdersReportingService
{
    private readonly IAuditWriter _auditWriter = auditWriter ?? NullAuditWriter.Instance;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> ValidReturnConditions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Sellable", "Damaged", "Defective", "Opened"
    };

    public async Task<OrdersPagedResult<AdminOrderListItemDto>> ListAsync(
        AdminOrderListFilter filter,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        IReadOnlyList<string>? matchedCustomerIds = null;
        if (!string.IsNullOrWhiteSpace(filter.CustomerQuery) && customerDirectory is not null)
        {
            matchedCustomerIds = await customerDirectory.FindMatchingCustomerIdsAsync(filter.CustomerQuery.Trim(), 500, cancellationToken);
            if (matchedCustomerIds.Count == 0 && string.IsNullOrWhiteSpace(filter.Search))
                return new OrdersPagedResult<AdminOrderListItemDto>([], page, pageSize, 0);
        }

        var query = db.Orders.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(filter.CustomerId))
        {
            var cid = CustomerId.From(filter.CustomerId.Trim());
            query = query.Where(o => o.CustomerId == cid);
        }
        else if (matchedCustomerIds is { Count: > 0 })
        {
            var cids = matchedCustomerIds.Select(CustomerId.From).ToArray();
            query = query.Where(o => cids.Contains(o.CustomerId));
        }

        if (filter.Status.HasValue)
            query = query.Where(o => o.Status == filter.Status.Value);

        if (filter.PaymentStatus.HasValue)
            query = query.Where(o => o.PaymentStatus == filter.PaymentStatus.Value);

        if (filter.PaymentMethod.HasValue)
            query = query.Where(o => o.PaymentMethod == filter.PaymentMethod.Value);

        if (filter.FromUtc.HasValue)
            query = query.Where(o => o.CreatedAt >= DateTime.SpecifyKind(filter.FromUtc.Value, DateTimeKind.Utc));

        if (filter.ToUtc.HasValue)
            query = query.Where(o => o.CreatedAt <= DateTime.SpecifyKind(filter.ToUtc.Value, DateTimeKind.Utc));

        if (filter.MinTotal.HasValue)
            query = query.Where(o => EF.Property<decimal>(o, Order.TotalFieldName) >= filter.MinTotal.Value);

        if (filter.MaxTotal.HasValue)
            query = query.Where(o => EF.Property<decimal>(o, Order.TotalFieldName) <= filter.MaxTotal.Value);

        var rawRows = await query
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.CustomerId,
                o.Status,
                o.PaymentMethod,
                o.PaymentStatus,
                ItemCount = o.Items.Sum(i => i.Quantity),
                Subtotal = EF.Property<decimal>(o, Order.SubtotalFieldName),
                DiscountAmount = EF.Property<decimal>(o, Order.DiscountFieldName),
                ShippingCost = EF.Property<decimal>(o, Order.ShippingCostFieldName),
                TaxAmount = EF.Property<decimal>(o, Order.TaxFieldName),
                TotalAmount = EF.Property<decimal>(o, Order.TotalFieldName),
                o.Currency,
                o.CreatedAt,
                o.PaidAt,
                o.ProcessingStartedAt,
                o.ShippedAt,
                o.DeliveredAt,
                o.CancelledAt,
                o.RefundedAt,
                RowVersion = EF.Property<byte[]>(o, "RowVersion")
            })
            .ToListAsync(cancellationToken);

        var orderIds = rawRows.Select(r => r.Id.Value).ToArray();
        var shipmentStats = orderIds.Length == 0
            ? new Dictionary<Guid, (int Total, int Dispatched, int Delivered)>()
            : (await db.OrderShipments.AsNoTracking()
                .Where(s => orderIds.Contains(s.OrderId))
                .Select(s => new { s.OrderId, s.Status })
                .ToListAsync(cancellationToken))
                .GroupBy(s => s.OrderId)
                .ToDictionary(
                    g => g.Key,
                    g => (
                        Total: g.Count(),
                        Dispatched: g.Count(x => x.Status is "Dispatched" or "Delivered"),
                        Delivered: g.Count(x => x.Status == "Delivered")));

        var pendingFollowUpOrderIds = orderIds.Length == 0
            ? new HashSet<Guid>()
            : (await db.OrderPendingFollowUps.AsNoTracking()
                .Where(f => orderIds.Contains(f.OrderId) && f.Status != "Succeeded")
                .Select(f => f.OrderId)
                .Distinct()
                .ToListAsync(cancellationToken))
                .ToHashSet();

        var customerIds = rawRows.Select(r => r.CustomerId.Value).Distinct(StringComparer.Ordinal).ToArray();
        var customersById = customerIds.Length == 0 || customerDirectory is null
            ? new Dictionary<string, CustomerDirectoryRecord>(StringComparer.Ordinal)
            : await customerDirectory.GetByIdsAsync(customerIds, cancellationToken);

        IEnumerable<AdminOrderListItemDto> items = rawRows.Select(r =>
        {
            var id = r.Id.Value;
            var cid = r.CustomerId.Value;
            customersById.TryGetValue(cid, out var cust);
            shipmentStats.TryGetValue(id, out var ships);
            var hasFollowUp = pendingFollowUpOrderIds.Contains(id);
            var reasons = ComputeAttentionReasons(r.Status, r.PaymentMethod, r.PaymentStatus, r.CreatedAt, r.PaidAt, r.ProcessingStartedAt, r.ShippedAt, hasFollowUp, nowUtc);
            return new AdminOrderListItemDto(
                id,
                r.OrderNumber.Value,
                cid,
                cust?.FullName,
                cust?.Email,
                r.Status,
                r.PaymentStatus,
                r.ItemCount,
                r.Subtotal,
                r.DiscountAmount,
                r.ShippingCost,
                r.TaxAmount,
                r.TotalAmount,
                r.Currency.Code,
                DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                ToUtc(r.PaidAt),
                ToUtc(r.ProcessingStartedAt),
                ToUtc(r.ShippedAt),
                ToUtc(r.DeliveredAt),
                ToUtc(r.CancelledAt),
                ToUtc(r.RefundedAt),
                ships.Total,
                ships.Dispatched,
                ships.Delivered,
                hasFollowUp,
                reasons.Count > 0,
                reasons,
                r.RowVersion is { Length: > 0 } rv ? Convert.ToBase64String(rv) : string.Empty,
                r.PaymentMethod);
        });

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            items = items.Where(o =>
                o.OrderNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                o.CustomerId.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (o.CustomerName != null && o.CustomerName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (o.CustomerEmail != null && o.CustomerEmail.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        if (filter.AttentionOnly)
            items = items.Where(o => o.RequiresAttention);

        if (!string.IsNullOrWhiteSpace(filter.AttentionReason))
        {
            var reasonFilter = filter.AttentionReason.Trim();
            items = items.Where(o => o.AttentionReasons.Any(r => string.Equals(r, reasonFilter, StringComparison.OrdinalIgnoreCase)));
        }

        var sorted = (filter.SortBy?.ToLowerInvariant(), filter.SortDesc) switch
        {
            ("totalamount", true) => items.OrderByDescending(o => o.TotalAmount).ThenByDescending(o => o.CreatedAt),
            ("totalamount", false) => items.OrderBy(o => o.TotalAmount).ThenByDescending(o => o.CreatedAt),
            ("status", true) => items.OrderByDescending(o => o.Status).ThenByDescending(o => o.CreatedAt),
            ("status", false) => items.OrderBy(o => o.Status).ThenByDescending(o => o.CreatedAt),
            ("paidat", true) => items.OrderByDescending(o => o.PaidAt ?? DateTime.MinValue).ThenByDescending(o => o.CreatedAt),
            ("paidat", false) => items.OrderBy(o => o.PaidAt ?? DateTime.MaxValue).ThenBy(o => o.CreatedAt),
            (_, false) => items.OrderBy(o => o.CreatedAt).ThenBy(o => o.Id),
            _ => items.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
        };

        var materialized = sorted.ToArray();
        var pageItems = materialized.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return new OrdersPagedResult<AdminOrderListItemDto>(pageItems, page, pageSize, materialized.Length);
    }

    public async Task<AdminOrderDetailDto?> GetDetailAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var typedId = OrderId.From(orderId);
        var order = await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return null;

        var rowVersion = await db.Orders.AsNoTracking()
            .Where(o => o.Id == typedId)
            .Select(o => EF.Property<byte[]>(o, "RowVersion"))
            .SingleAsync(cancellationToken);

        var shipments = await db.OrderShipments.AsNoTracking()
            .Where(s => s.OrderId == orderId)
            .OrderBy(s => s.WarehouseCode)
            .ThenBy(s => s.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var notes = await db.OrderNotes.AsNoTracking()
            .Where(n => n.OrderId == orderId)
            .OrderByDescending(n => n.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var timeline = await db.OrderTimelineEvents.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(cancellationToken);

        var returns = await db.OrderReturns.AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.OrderId == orderId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var followUps = await db.OrderPendingFollowUps.AsNoTracking()
            .Where(f => f.OrderId == orderId)
            .OrderByDescending(f => f.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var customers = customerDirectory is null
            ? new Dictionary<string, CustomerDirectoryRecord>(StringComparer.Ordinal)
            : await customerDirectory.GetByIdsAsync([order.CustomerId.Value], cancellationToken);
        customers.TryGetValue(order.CustomerId.Value, out var customer);

        var returnedByItemId = returns
            .SelectMany(r => r.Items)
            .GroupBy(i => i.OrderItemId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var hasPendingFollowUp = followUps.Any(f => f.Status != "Succeeded");
        var attentionReasons = ComputeAttentionReasons(
            order.Status, order.PaymentMethod, order.PaymentStatus, order.CreatedAt, order.PaidAt, order.ProcessingStartedAt, order.ShippedAt, hasPendingFollowUp, nowUtc);

        var synthesizedTimeline = BuildTimelineWithOrderMilestones(order, timeline);
        var permittedActions = ComputePermittedActions(order, shipments, returnedByItemId, followUps);

        return new AdminOrderDetailDto(
            order.Id.Value,
            order.OrderNumber.Value,
            order.CustomerId.Value,
            customer?.FullName,
            customer?.Email,
            order.Status,
            order.PaymentStatus,
            MapAddress(order.ShippingAddress),
            order.BillingAddress is null ? null : MapAddress(order.BillingAddress),
            order.ShippingMethodCode,
            order.ShippingMethodName,
            order.CouponCode,
            order.Subtotal.Amount,
            order.DiscountAmount.Amount,
            order.ShippingCost.Amount,
            order.TaxAmount.Amount,
            order.TotalAmount.Amount,
            order.Currency.Code,
            order.ReservationId,
            ToUtc(order.ReservationExpiresAt),
            order.PaymentProvider,
            order.PaymentIntentId,
            order.PaymentFailureReason,
            order.CancellationReason,
            order.RefundReason,
            order.ShippingCarrier,
            order.ShippingTrackingNumber,
            DateTime.SpecifyKind(order.CreatedAt, DateTimeKind.Utc),
            ToUtc(order.UpdatedAt),
            ToUtc(order.PaidAt),
            ToUtc(order.ProcessingStartedAt),
            ToUtc(order.ShippedAt),
            ToUtc(order.DeliveredAt),
            ToUtc(order.CancelledAt),
            ToUtc(order.RefundedAt),
            rowVersion is { Length: > 0 } ? Convert.ToBase64String(rowVersion) : string.Empty,
            attentionReasons.Count > 0,
            attentionReasons,
            permittedActions,
            order.Items.OrderBy(i => i.ProductName).ThenBy(i => i.Id.Value).Select(i =>
            {
                var retQty = returnedByItemId.GetValueOrDefault(i.Id.Value, 0);
                return new AdminOrderItemDetailDto(
                    i.Id.Value,
                    i.ProductId,
                    i.ProductVariantId,
                    i.ProductName,
                    i.ProductSku,
                    i.VariantSku,
                    i.VariantSku ?? i.ProductSku,
                    i.Size,
                    i.Color,
                    i.ImageUrl,
                    i.CategoryId,
                    i.CategoryName,
                    i.UnitPrice.Amount,
                    i.Quantity,
                    retQty,
                    Math.Max(0, i.Quantity - retQty),
                    i.LineTotal.Amount,
                    i.Currency.Code);
            }).ToArray(),
            shipments.Select(MapShipment).ToArray(),
            notes.Select(n => new AdminOrderNoteDto(
                n.Id, n.OrderId, n.Body, n.AuthorActorId, n.AuthorDisplayName, DateTime.SpecifyKind(n.CreatedAtUtc, DateTimeKind.Utc))).ToArray(),
            synthesizedTimeline,
            returns.Select(MapReturn).ToArray(),
            followUps.Select(f => new AdminOrderFollowUpDto(
                f.Id, f.OrderId, f.Kind, f.Status, f.TargetReference, f.LastError, f.AttemptCount,
                DateTime.SpecifyKind(f.CreatedAtUtc, DateTimeKind.Utc), ToUtc(f.LastAttemptedAtUtc), ToUtc(f.ResolvedAtUtc))).ToArray(),
            order.PaymentMethod);
    }

    public async Task<Result<AdminOrderDetailDto>> ProcessOrderAsync(
        Guid orderId,
        string? expectedVersion,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        // Query Inventory reservations BEFORE starting Orders DB transaction.
        var reservationsResult = await inventoryReservations.GetReservationsByOrderAsync(orderId, cancellationToken);
        var activeReservations = reservationsResult.IsSuccess ? reservationsResult.Value : [];

        var typedId = OrderId.From(orderId);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.Include(o => o.Items).SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

        if (!MatchesOrderVersion(order, expectedVersion))
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);

        var canProcessOrder =
            (order.Status == OrderStatus.Paid && order.PaymentStatus == PaymentStatus.Captured) ||
            (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
             order.Status == OrderStatus.PendingPayment &&
             order.PaymentStatus == PaymentStatus.Pending);

        if (!canProcessOrder)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        var previousStatus = order.Status;
        order.StartProcessing(utcNow);

        var existingShipments = await db.OrderShipments.Where(s => s.OrderId == orderId).ToListAsync(cancellationToken);
        if (existingShipments.Count == 0)
        {
            var chosenRes = activeReservations
                .OrderByDescending(r => r.FulfilledAt ?? r.CreatedAt)
                .FirstOrDefault(r => r.Items.Count > 0);

            var itemsByKey = order.Items.ToDictionary(i => (i.ProductId, i.ProductVariantId));
            if (chosenRes is not null)
            {
                foreach (var whGroup in chosenRes.Items.GroupBy(i => (i.WarehouseId, i.WarehouseCode)))
                {
                    var lines = whGroup.Select(ri =>
                    {
                        itemsByKey.TryGetValue((ri.ProductId, ri.ProductVariantId), out var oi);
                        return new ShipmentLineItemDto(
                            ri.ProductId,
                            ri.ProductVariantId,
                            oi?.ProductName ?? "Ordered Item",
                            oi?.VariantSku ?? oi?.ProductSku ?? string.Empty,
                            ri.Quantity);
                    }).ToArray();

                    db.OrderShipments.Add(new OrderShipment
                    {
                        Id = Guid.CreateVersion7(),
                        OrderId = orderId,
                        WarehouseId = whGroup.Key.WarehouseId,
                        WarehouseCode = whGroup.Key.WarehouseCode,
                        WarehouseName = whGroup.Key.WarehouseCode,
                        Status = "Pending",
                        ItemsJson = JsonSerializer.Serialize(lines, JsonOptions),
                        CreatedAtUtc = utcNow
                    });
                }
            }
            else
            {
                var lines = order.Items.Select(oi => new ShipmentLineItemDto(
                    oi.ProductId, oi.ProductVariantId, oi.ProductName, oi.VariantSku ?? oi.ProductSku, oi.Quantity)).ToArray();
                db.OrderShipments.Add(new OrderShipment
                {
                    Id = Guid.CreateVersion7(),
                    OrderId = orderId,
                    WarehouseId = Guid.Empty,
                    WarehouseCode = "DEFAULT",
                    WarehouseName = "Primary Fulfillment",
                    Status = "Pending",
                    ItemsJson = JsonSerializer.Serialize(lines, JsonOptions),
                    CreatedAtUtc = utcNow
                });
            }
        }

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "order.processing_started",
            FromStatus = previousStatus.ToString(),
            ToStatus = OrderStatus.Processing.ToString(),
            Summary = order.PaymentMethod == PaymentMethod.CashOnDelivery
                ? "Cash on Delivery order entered processing and fulfillment shipments were prepared (payment due on delivery)."
                : "Order entered processing and fulfillment shipments were prepared.",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.processing_started",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            BeforeValues: new Dictionary<string, object?> { ["status"] = previousStatus.ToString() },
            AfterValues: new Dictionary<string, object?> { ["status"] = "Processing" }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> DispatchShipmentAsync(
        Guid orderId,
        Guid shipmentId,
        DispatchShipmentInput input,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var hasTracking = !string.IsNullOrWhiteSpace(input.Carrier) && !string.IsNullOrWhiteSpace(input.TrackingNumber);
        var hasUntracked = !string.IsNullOrWhiteSpace(input.UntrackedReason);
        if (!hasTracking && !hasUntracked)
        {
            return Result<AdminOrderDetailDto>.Failure(new Error(
                "orders.shipment_tracking_required",
                "Provide both Carrier and TrackingNumber, or specify an explicit UntrackedReason.",
                ErrorKind.Validation));
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var typedId = OrderId.From(orderId);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

        if (order.Status != OrderStatus.Processing)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        var shipments = await db.OrderShipments.Where(s => s.OrderId == orderId).ToListAsync(cancellationToken);
        var shipment = shipments.SingleOrDefault(s => s.Id == shipmentId);
        if (shipment is null)
            return Result<AdminOrderDetailDto>.Failure(new Error("orders.shipment_not_found", "Shipment was not found for this order.", ErrorKind.NotFound));

        if (!MatchesShipmentVersion(shipment, input.ExpectedVersion))
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);

        if (shipment.Status != "Pending")
            return Result<AdminOrderDetailDto>.Failure(Error.Conflict("orders.shipment_already_dispatched", $"Shipment is already '{shipment.Status}'."));

        shipment.Status = "Dispatched";
        shipment.Carrier = string.IsNullOrWhiteSpace(input.Carrier) ? null : input.Carrier.Trim();
        shipment.TrackingNumber = string.IsNullOrWhiteSpace(input.TrackingNumber) ? null : input.TrackingNumber.Trim();
        shipment.UntrackedReason = string.IsNullOrWhiteSpace(input.UntrackedReason) ? null : input.UntrackedReason.Trim();
        shipment.DispatchedAtUtc = utcNow;
        shipment.DispatchedByActorId = actor.ActorId;

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.shipment_dispatched",
            FromStatus = "Pending",
            ToStatus = "Dispatched",
            Summary = hasTracking
                ? $"Warehouse {shipment.WarehouseCode} dispatched via {shipment.Carrier} ({shipment.TrackingNumber})."
                : $"Warehouse {shipment.WarehouseCode} dispatched untracked: {shipment.UntrackedReason}.",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        var transitionedOrder = false;
        if (shipments.All(s => s.Status is "Dispatched" or "Delivered"))
        {
            var carriers = shipments.Where(s => !string.IsNullOrWhiteSpace(s.Carrier)).Select(s => s.Carrier!).Distinct().ToArray();
            var trackings = shipments.Where(s => !string.IsNullOrWhiteSpace(s.TrackingNumber)).Select(s => s.TrackingNumber!).Distinct().ToArray();
            var summaryCarrier = carriers.Length switch
            {
                0 => null,
                1 => carriers[0],
                _ => "Multiple carriers"
            };
            var joinedTracking = trackings.Length == 0 ? null : string.Join(", ", trackings);
            if (joinedTracking is { Length: > Order.ShippingTrackingNumberMaxLength })
                joinedTracking = trackings[0];

            order.MarkAsShipped(summaryCarrier, joinedTracking, utcNow);
            transitionedOrder = true;
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                EventType = "orders.shipped",
                FromStatus = OrderStatus.Processing.ToString(),
                ToStatus = OrderStatus.Shipped.ToString(),
                Summary = "All warehouse shipments dispatched; order marked Shipped.",
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                OccurredAtUtc = utcNow
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.shipment_dispatched",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["shipmentId"] = shipmentId.ToString("D"),
                ["warehouseCode"] = shipment.WarehouseCode,
                ["carrier"] = shipment.Carrier,
                ["trackingNumber"] = shipment.TrackingNumber,
                ["untrackedReason"] = shipment.UntrackedReason,
                ["orderTransitionedToShipped"] = transitionedOrder
            }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> DeliverShipmentAsync(
        Guid orderId,
        Guid shipmentId,
        string? expectedVersion,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var typedId = OrderId.From(orderId);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

        if (order.Status is not (OrderStatus.Processing or OrderStatus.Shipped))
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        var shipments = await db.OrderShipments.Where(s => s.OrderId == orderId).ToListAsync(cancellationToken);
        var shipment = shipments.SingleOrDefault(s => s.Id == shipmentId);
        if (shipment is null)
            return Result<AdminOrderDetailDto>.Failure(new Error("orders.shipment_not_found", "Shipment was not found for this order.", ErrorKind.NotFound));

        if (!MatchesShipmentVersion(shipment, expectedVersion))
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);

        if (shipment.Status != "Dispatched")
            return Result<AdminOrderDetailDto>.Failure(Error.Conflict("orders.shipment_not_dispatched", "Shipment must be dispatched before it can be marked delivered."));

        shipment.Status = "Delivered";
        shipment.DeliveredAtUtc = utcNow;
        shipment.DeliveredByActorId = actor.ActorId;

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.shipment_delivered",
            FromStatus = "Dispatched",
            ToStatus = "Delivered",
            Summary = $"Warehouse {shipment.WarehouseCode} shipment marked delivered.",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        var transitionedOrder = false;
        if (shipments.All(s => s.Status == "Delivered") && order.Status == OrderStatus.Shipped)
        {
            order.MarkAsDelivered(utcNow);
            transitionedOrder = true;
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                EventType = "orders.delivered",
                FromStatus = OrderStatus.Shipped.ToString(),
                ToStatus = OrderStatus.Delivered.ToString(),
                Summary = "All warehouse shipments delivered; order marked Delivered.",
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                OccurredAtUtc = utcNow
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.shipment_delivered",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["shipmentId"] = shipmentId.ToString("D"),
                ["warehouseCode"] = shipment.WarehouseCode,
                ["orderTransitionedToDelivered"] = transitionedOrder
            }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> ShipOrderLegacyAsync(
        Guid orderId,
        string? carrier,
        string? trackingNumber,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var typedId = OrderId.From(orderId);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);
        if (order.Status != OrderStatus.Processing)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        var shipments = await db.OrderShipments.Where(s => s.OrderId == orderId).ToListAsync(cancellationToken);
        foreach (var s in shipments.Where(x => x.Status == "Pending"))
        {
            s.Status = "Dispatched";
            s.Carrier = string.IsNullOrWhiteSpace(carrier) ? s.Carrier : carrier.Trim();
            s.TrackingNumber = string.IsNullOrWhiteSpace(trackingNumber) ? s.TrackingNumber : trackingNumber.Trim();
            s.DispatchedAtUtc = utcNow;
            s.DispatchedByActorId = actor.ActorId;
        }

        order.MarkAsShipped(carrier, trackingNumber, utcNow);
        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.shipped",
            FromStatus = OrderStatus.Processing.ToString(),
            ToStatus = OrderStatus.Shipped.ToString(),
            Summary = string.IsNullOrWhiteSpace(trackingNumber)
                ? "Order marked Shipped."
                : $"Order marked Shipped ({carrier} {trackingNumber}).",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.shipped",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?> { ["carrier"] = carrier, ["trackingNumber"] = trackingNumber }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> DeliverOrderLegacyAsync(
        Guid orderId,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var typedId = OrderId.From(orderId);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);
        if (order.Status != OrderStatus.Shipped)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        var shipments = await db.OrderShipments.Where(s => s.OrderId == orderId).ToListAsync(cancellationToken);
        foreach (var s in shipments.Where(x => x.Status != "Delivered"))
        {
            s.Status = "Delivered";
            s.DeliveredAtUtc = utcNow;
            s.DeliveredByActorId = actor.ActorId;
        }

        order.MarkAsDelivered(utcNow);
        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.delivered",
            FromStatus = OrderStatus.Shipped.ToString(),
            ToStatus = OrderStatus.Delivered.ToString(),
            Summary = "Order marked Delivered.",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.delivered",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?> { ["status"] = "Delivered" }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> CancelPendingOrderAsync(
        Guid orderId,
        string reason,
        string? expectedVersion,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > Order.ReasonMaxLength)
            return Result<AdminOrderDetailDto>.Failure(new Error("orders.validation", $"Cancellation reason is required (max {Order.ReasonMaxLength} chars).", ErrorKind.Validation, "Reason"));

        var trimmedReason = reason.Trim();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var typedId = OrderId.From(orderId);
        Guid? reservationToRelease;
        string? paymentIntentToCancel;
        var cancelledPaymentMethod = PaymentMethod.Stripe;

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
            if (order is null)
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

            if (!MatchesOrderVersion(order, expectedVersion))
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);

            var canCancelCodProcessing = false;
            if (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
                order.Status == OrderStatus.Processing &&
                order.PaymentStatus == PaymentStatus.Pending)
            {
                var shipments = await db.OrderShipments.AsNoTracking()
                    .Where(s => s.OrderId == orderId)
                    .Select(s => s.Status)
                    .ToListAsync(cancellationToken);
                canCancelCodProcessing = shipments.All(s => s == "Pending");
            }

            if (order.Status != OrderStatus.PendingPayment && !canCancelCodProcessing)
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

            var previousStatus = order.Status;
            reservationToRelease = order.ReservationId;
            paymentIntentToCancel = order.PaymentIntentId;
            cancelledPaymentMethod = order.PaymentMethod;

            order.Cancel(trimmedReason, utcNow);
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                EventType = "orders.cancelled",
                FromStatus = previousStatus.ToString(),
                ToStatus = OrderStatus.Cancelled.ToString(),
                Summary = $"Unpaid order cancelled by staff: {trimmedReason}",
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                OccurredAtUtc = utcNow
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
            }
        }

        var followUpsCreated = 0;
        if (reservationToRelease.HasValue)
        {
            var err = await TryReleaseOrRestockReservationAsync(orderId, reservationToRelease.Value, trimmedReason, actor.ActorId, cancellationToken);
            if (err is not null)
            {
                db.OrderPendingFollowUps.Add(new OrderPendingFollowUp
                {
                    Id = Guid.CreateVersion7(),
                    OrderId = orderId,
                    Kind = "ReleaseReservation",
                    Status = "Pending",
                    TargetReference = reservationToRelease.Value.ToString("D"),
                    LastError = err,
                    AttemptCount = 1,
                    CreatedAtUtc = utcNow,
                    LastAttemptedAtUtc = utcNow
                });
                followUpsCreated++;
            }
        }

        if (cancelledPaymentMethod == PaymentMethod.CashOnDelivery)
        {
            if (paymentsService is not null)
            {
                var err = await TryCancelCodPaymentAsync(orderId, paymentIntentToCancel, trimmedReason, cancellationToken);
                if (err is not null)
                {
                    db.OrderPendingFollowUps.Add(new OrderPendingFollowUp
                    {
                        Id = Guid.CreateVersion7(),
                        OrderId = orderId,
                        Kind = "CancelPaymentIntent",
                        Status = "Pending",
                        TargetReference = paymentIntentToCancel ?? orderId.ToString("D"),
                        LastError = err,
                        AttemptCount = 1,
                        CreatedAtUtc = utcNow,
                        LastAttemptedAtUtc = utcNow
                    });
                    followUpsCreated++;
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(paymentIntentToCancel))
        {
            var err = await TryCancelPaymentAsync(orderId, paymentIntentToCancel, cancellationToken);
            if (err is not null)
            {
                db.OrderPendingFollowUps.Add(new OrderPendingFollowUp
                {
                    Id = Guid.CreateVersion7(),
                    OrderId = orderId,
                    Kind = "CancelPaymentIntent",
                    Status = "Pending",
                    TargetReference = paymentIntentToCancel,
                    LastError = err,
                    AttemptCount = 1,
                    CreatedAtUtc = utcNow,
                    LastAttemptedAtUtc = utcNow
                });
                followUpsCreated++;
            }
        }

        if (followUpsCreated > 0)
            await db.SaveChangesAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.cancelled_by_staff",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: followUpsCreated == 0 ? "Succeeded" : "PartialFollowUpPending",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: trimmedReason,
            AfterValues: new Dictionary<string, object?> { ["status"] = "Cancelled", ["followUpsCreated"] = followUpsCreated }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> ConfirmCashOnDeliveryPaymentAsync(
        Guid orderId,
        string? notes,
        string? expectedVersion,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var normalizedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (normalizedNotes is { Length: > Order.ReasonMaxLength })
        {
            return Result<AdminOrderDetailDto>.Failure(new Error(
                "orders.validation",
                $"Collection notes cannot exceed {Order.ReasonMaxLength} characters.",
                ErrorKind.Validation,
                "Notes"));
        }

        var typedId = OrderId.From(orderId);
        var snapshot = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (snapshot is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

        if (!string.IsNullOrWhiteSpace(expectedVersion))
        {
            var currentRowVersion = await db.Orders.AsNoTracking()
                .Where(o => o.Id == typedId)
                .Select(o => EF.Property<byte[]>(o, "RowVersion"))
                .SingleAsync(cancellationToken);

            if (currentRowVersion is not { Length: > 0 } ||
                !string.Equals(Convert.ToBase64String(currentRowVersion), expectedVersion.Trim().Trim('"'), StringComparison.Ordinal))
            {
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
            }
        }

        if (snapshot.PaymentMethod != PaymentMethod.CashOnDelivery)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.CodPaymentRequired);

        if (snapshot.PaymentStatus == PaymentStatus.Captured)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.PaymentAlreadyConfirmed);

        if (snapshot.Status != OrderStatus.Delivered || snapshot.PaymentStatus != PaymentStatus.Pending)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

        // Step 1: Confirm COD payment in Payments module (updates Payment -> Succeeded & records ledger Capture).
        string confirmedPaymentRef = snapshot.PaymentIntentId ?? $"cod-{orderId:N}";
        var paymentConfirmedByModule = false;
        if (paymentsService is not null)
        {
            var paymentConfirmResult = await paymentsService.ConfirmCashOnDeliveryPaymentAsync(
                new ConfirmCashOnDeliveryPaymentRequest(
                    orderId,
                    snapshot.TotalAmount.Amount,
                    snapshot.Currency.Code,
                    actor.ActorId,
                    normalizedNotes),
                cancellationToken);

            if (!paymentConfirmResult.IsSuccess)
            {
                if (paymentConfirmResult.Errors.Any(e => e.Code == "payments.already_confirmed"))
                    return Result<AdminOrderDetailDto>.Failure(OrdersErrors.PaymentAlreadyConfirmed);
                if (paymentConfirmResult.Errors.Any(e => e.Code == "payments.cod_payment_required"))
                    return Result<AdminOrderDetailDto>.Failure(OrdersErrors.CodPaymentRequired);
                if (paymentConfirmResult.Errors.Any(e => e.Code == "payments.invalid_status_transition"))
                    return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);
                if (!paymentConfirmResult.Errors.Any(e => e.Code == "payments.not_found"))
                    return Result<AdminOrderDetailDto>.Failure(paymentConfirmResult.Errors);
            }
            else
            {
                confirmedPaymentRef = paymentConfirmResult.Value.PaymentReference;
                paymentConfirmedByModule = true;
            }
        }

        // Step 2: Transition Order payment status -> Captured inside OrdersDbContext transaction
        // (or reconcile cleanly if the Payments outbox flush in Step 1 already applied PaymentSucceededIntegrationEvent).
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == typedId, cancellationToken);
        if (order is null)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.OrderNotFound);

        if (order.PaymentMethod != PaymentMethod.CashOnDelivery)
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.CodPaymentRequired);

        if (order.PaymentStatus == PaymentStatus.Pending)
        {
            if (order.Status != OrderStatus.Delivered)
                return Result<AdminOrderDetailDto>.Failure(OrdersErrors.InvalidStatusTransition);

            order.ConfirmCashOnDeliveryPayment(confirmedPaymentRef, order.TotalAmount, utcNow);
        }
        else if (!(paymentConfirmedByModule && order.PaymentStatus == PaymentStatus.Captured))
        {
            return Result<AdminOrderDetailDto>.Failure(
                order.PaymentStatus == PaymentStatus.Captured
                    ? OrdersErrors.PaymentAlreadyConfirmed
                    : OrdersErrors.InvalidStatusTransition);
        }

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.cod_payment_confirmed",
            FromStatus = PaymentStatus.Pending.ToString(),
            ToStatus = PaymentStatus.Captured.ToString(),
            Summary = normalizedNotes is null
                ? $"Cash on Delivery payment collected ({order.TotalAmount.Amount:F2} {order.Currency.Code})."
                : $"Cash on Delivery payment collected ({order.TotalAmount.Amount:F2} {order.Currency.Code}): {normalizedNotes}",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminOrderDetailDto>.Failure(OrdersErrors.ConcurrentModification);
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.cod_payment_confirmed",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: normalizedNotes,
            BeforeValues: new Dictionary<string, object?> { ["paymentStatus"] = "Pending" },
            AfterValues: new Dictionary<string, object?>
            {
                ["paymentStatus"] = "Captured",
                ["paymentMethod"] = "CashOnDelivery",
                ["amount"] = order.TotalAmount.Amount,
                ["currency"] = order.Currency.Code
            }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderDetailDto>> RetryFollowUpAsync(
        Guid orderId,
        Guid followUpId,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var followUp = await db.OrderPendingFollowUps
            .SingleOrDefaultAsync(f => f.Id == followUpId && f.OrderId == orderId, cancellationToken);
        if (followUp is null)
            return Result<AdminOrderDetailDto>.Failure(new Error("orders.followup_not_found", "Pending follow-up record was not found.", ErrorKind.NotFound));

        if (followUp.Status == "Succeeded")
            return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        string? error = null;

        if (followUp.Kind == "ReleaseReservation" && Guid.TryParse(followUp.TargetReference, out var resId))
        {
            error = await TryReleaseOrRestockReservationAsync(orderId, resId, "Staff follow-up retry for cancelled order", actor.ActorId, cancellationToken);
        }
        else if (followUp.Kind == "CancelPaymentIntent" && !string.IsNullOrWhiteSpace(followUp.TargetReference))
        {
            error = await TryCancelPaymentAsync(orderId, followUp.TargetReference, cancellationToken);
        }
        else
        {
            error = $"Unsupported follow-up kind '{followUp.Kind}'.";
        }

        followUp.AttemptCount++;
        followUp.LastAttemptedAtUtc = utcNow;
        if (error is null)
        {
            followUp.Status = "Succeeded";
            followUp.LastError = null;
            followUp.ResolvedAtUtc = utcNow;
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                EventType = "orders.followup_resolved",
                Summary = $"Follow-up '{followUp.Kind}' succeeded on attempt {followUp.AttemptCount}.",
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                OccurredAtUtc = utcNow
            });
        }
        else
        {
            followUp.Status = "Failed";
            followUp.LastError = error;
        }

        await db.SaveChangesAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.followup_retried",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: error is null ? "Succeeded" : "Failed",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?> { ["followUpId"] = followUpId.ToString("D"), ["kind"] = followUp.Kind, ["status"] = followUp.Status }), cancellationToken);

        return Result<AdminOrderDetailDto>.Success((await GetDetailAsync(orderId, cancellationToken))!);
    }

    public async Task<Result<AdminOrderNoteDto>> AddNoteAsync(
        Guid orderId,
        string body,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 2000)
            return Result<AdminOrderNoteDto>.Failure(new Error("orders.validation", "Note body is required (max 2000 characters).", ErrorKind.Validation, "Body"));

        var exists = await db.Orders.AsNoTracking().AnyAsync(o => o.Id == OrderId.From(orderId), cancellationToken);
        if (!exists)
            return Result<AdminOrderNoteDto>.Failure(OrdersErrors.OrderNotFound);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var note = new OrderNote
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            Body = body.Trim(),
            AuthorActorId = actor.ActorId,
            AuthorDisplayName = actor.DisplayName,
            CreatedAtUtc = utcNow
        };

        db.OrderNotes.Add(note);
        await db.SaveChangesAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.note_added",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?> { ["noteId"] = note.Id.ToString("D") }), cancellationToken);

        return Result<AdminOrderNoteDto>.Success(new AdminOrderNoteDto(
            note.Id, note.OrderId, note.Body, note.AuthorActorId, note.AuthorDisplayName, DateTime.SpecifyKind(note.CreatedAtUtc, DateTimeKind.Utc)));
    }

    public async Task<Result<AdminOrderReturnDto>> RecordReturnAsync(
        Guid orderId,
        RecordOrderReturnInput input,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500)
            return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", "Return reason is required (max 500 characters).", ErrorKind.Validation, "Reason"));
        if (string.IsNullOrWhiteSpace(input.IdempotencyKey) || input.IdempotencyKey.Trim().Length > 128)
            return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", "IdempotencyKey is required.", ErrorKind.Validation, "IdempotencyKey"));
        if (input.Items is null || input.Items.Count == 0)
            return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", "At least one return line item is required.", ErrorKind.Validation, "Items"));

        var idemKey = input.IdempotencyKey.Trim();
        var existing = await db.OrderReturns.AsNoTracking()
            .Include(r => r.Items)
            .SingleOrDefaultAsync(r => r.OrderId == orderId && r.IdempotencyKey == idemKey, cancellationToken);
        if (existing is not null)
            return Result<AdminOrderReturnDto>.Success(MapReturn(existing));

        foreach (var line in input.Items)
        {
            if (line.Quantity <= 0)
                return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", "Return quantity must be greater than zero.", ErrorKind.Validation));
            if (!ValidReturnConditions.Contains(line.Condition))
                return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", $"Invalid return condition '{line.Condition}'. Allowed: Sellable, Damaged, Defective, Opened.", ErrorKind.Validation));
            if (string.Equals(line.Condition, "Sellable", StringComparison.OrdinalIgnoreCase) && (!line.DestinationWarehouseId.HasValue || line.DestinationWarehouseId == Guid.Empty))
                return Result<AdminOrderReturnDto>.Failure(new Error("orders.validation", "Sellable return items require a destination warehouse for restocking.", ErrorKind.Validation));
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        OrderReturn createdReturn;
        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Lock parent order row so concurrent return requests cannot exceed ordered quantity!
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [Id] FROM [orders].[Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {orderId}",
                cancellationToken);

            var order = await db.Orders.Include(o => o.Items)
                .SingleOrDefaultAsync(o => o.Id == OrderId.From(orderId), cancellationToken);
            if (order is null)
                return Result<AdminOrderReturnDto>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status is not (OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Refunded))
                return Result<AdminOrderReturnDto>.Failure(Error.Conflict("orders.return_not_allowed", $"Physical returns cannot be recorded for an order in status '{order.Status}'."));

            var orderItemsById = order.Items.ToDictionary(i => i.Id.Value);
            var previousReturns = await db.OrderReturnItems.AsNoTracking()
                .Where(ri => db.OrderReturns.Any(r => r.Id == ri.OrderReturnId && r.OrderId == orderId))
                .GroupBy(ri => ri.OrderItemId)
                .Select(g => new { OrderItemId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.OrderItemId, x => x.Qty, cancellationToken);

            var requestedTotals = input.Items
                .GroupBy(i => i.OrderItemId)
                .ToDictionary(g => g.Key, g => g.Sum(x => (long)x.Quantity));
            foreach (var (oiId, reqQty) in requestedTotals)
            {
                if (!orderItemsById.TryGetValue(oiId, out var oi))
                    return Result<AdminOrderReturnDto>.Failure(new Error("orders.return_item_not_found", $"Order line {oiId:D} does not belong to this order.", ErrorKind.Validation));

                var already = (long)previousReturns.GetValueOrDefault(oiId, 0);
                if (reqQty <= 0 || already + reqQty > oi.Quantity)
                {
                    return Result<AdminOrderReturnDto>.Failure(Error.Conflict(
                        "orders.return_quantity_exceeded",
                        $"Cannot return {reqQty} of '{oi.ProductName}': {already} already returned out of {oi.Quantity} ordered."));
                }
            }

            createdReturn = new OrderReturn
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                Reason = input.Reason.Trim(),
                IdempotencyKey = idemKey,
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                CreatedAtUtc = utcNow,
                Items = input.Items.Select(line =>
                {
                    var oi = orderItemsById[line.OrderItemId];
                    var normalizedCond = ValidReturnConditions.First(c => string.Equals(c, line.Condition, StringComparison.OrdinalIgnoreCase));
                    return new OrderReturnItem
                    {
                        Id = Guid.CreateVersion7(),
                        OrderItemId = line.OrderItemId,
                        ProductId = oi.ProductId,
                        ProductVariantId = oi.ProductVariantId,
                        ProductName = oi.ProductName,
                        EffectiveSku = oi.VariantSku ?? oi.ProductSku,
                        Quantity = line.Quantity,
                        Condition = normalizedCond,
                        DestinationWarehouseId = string.Equals(normalizedCond, "Sellable", StringComparison.Ordinal) ? line.DestinationWarehouseId : null,
                        Restocked = false
                    };
                }).ToList()
            };

            db.OrderReturns.Add(createdReturn);
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                EventType = "orders.return_recorded",
                Summary = $"Recorded physical return ({createdReturn.Items.Sum(i => i.Quantity)} unit(s)): {createdReturn.Reason}",
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                OccurredAtUtc = utcNow
            });

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        // Restock ONLY Sellable items outside the Orders DB transaction, idempotent by ReturnItem.Id!
        var sellableLines = createdReturn.Items.Where(i => i.Condition == "Sellable" && i.DestinationWarehouseId.HasValue).ToArray();
        if (sellableLines.Length > 0 && inventoryReturns is not null)
        {
            foreach (var line in sellableLines)
            {
                var restockResult = await inventoryReturns.RestockReturnedLineAsync(
                    new RestockReturnLineRequest(
                        ReturnOperationId: line.Id,
                        OrderId: orderId,
                        ProductId: line.ProductId,
                        ProductVariantId: line.ProductVariantId,
                        DestinationWarehouseId: line.DestinationWarehouseId!.Value,
                        SellableQuantity: line.Quantity,
                        Reason: $"Customer return restock (Order {orderId:D}): {createdReturn.Reason}",
                        ActorId: actor.ActorId),
                    cancellationToken);

                var trackedLine = await db.OrderReturnItems.SingleAsync(x => x.Id == line.Id, cancellationToken);
                if (restockResult.IsSuccess)
                {
                    trackedLine.Restocked = true;
                    trackedLine.RestockMovementId = restockResult.Value.MovementId;
                    trackedLine.RestockError = null;
                }
                else
                {
                    trackedLine.Restocked = false;
                    trackedLine.RestockError = string.Join("; ", restockResult.Errors.Select(e => $"{e.Code}: {e.Message}"));
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.return_recorded",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: createdReturn.Reason,
            OperationId: idemKey,
            AfterValues: new Dictionary<string, object?>
            {
                ["returnId"] = createdReturn.Id.ToString("D"),
                ["totalUnits"] = createdReturn.Items.Sum(i => i.Quantity),
                ["sellableUnits"] = sellableLines.Sum(i => i.Quantity)
            }), cancellationToken);

        var reloaded = await db.OrderReturns.AsNoTracking().Include(r => r.Items).SingleAsync(r => r.Id == createdReturn.Id, cancellationToken);
        return Result<AdminOrderReturnDto>.Success(MapReturn(reloaded));
    }

    public async Task RecordRefundTimelineAsync(
        Guid orderId,
        string reason,
        OrderStaffActor actor,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            EventType = "orders.refunded",
            ToStatus = OrderStatus.Refunded.ToString(),
            Summary = $"Full refund executed by staff: {reason}",
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName,
            OccurredAtUtc = utcNow
        });
        await db.SaveChangesAsync(cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "orders.refunded",
            EntityType: "Order",
            EntityId: orderId.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.DisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason), cancellationToken);
    }

    public async Task<OrderAttentionSummaryDto> GetAttentionSummaryAsync(
        int attentionLimit = 10,
        int recentLimit = 8,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var allPage = await ListAsync(new AdminOrderListFilter(Page: 1, PageSize: 1000, SortBy: "createdAt", SortDesc: true), cancellationToken);
        var all = allPage.Items;

        var totalOrders = await db.Orders.AsNoTracking().CountAsync(cancellationToken);
        var pendingPayment = all.Count(o => o.Status == OrderStatus.PendingPayment);
        var attentionOrders = all.Where(o => o.RequiresAttention).ToArray();

        return new OrderAttentionSummaryDto(
            now,
            totalOrders,
            pendingPayment,
            attentionOrders.Length,
            attentionOrders.Count(o => o.AttentionReasons.Contains("paid_ready_to_process")),
            attentionOrders.Count(o => o.AttentionReasons.Contains("paid_overdue")),
            attentionOrders.Count(o => o.AttentionReasons.Contains("processing_overdue")),
            attentionOrders.Count(o => o.AttentionReasons.Contains("shipped_overdue")),
            attentionOrders.Count(o => o.AttentionReasons.Contains("pending_follow_up")),
            attentionOrders.Count(o => o.AttentionReasons.Contains("payment_failed")),
            attentionOrders.Take(Math.Clamp(attentionLimit, 1, 50)).ToArray(),
            all.Take(Math.Clamp(recentLimit, 1, 20)).ToArray());
    }

    public async Task<OrdersPeriodAnalyticsDto> GetPeriodAnalyticsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        TimeZoneInfo storeTimeZone,
        CancellationToken cancellationToken = default)
    {
        var fromDt = fromUtc.UtcDateTime;
        var toDt = toUtc.UtcDateTime;
        var duration = toDt - fromDt;
        var prevFromDt = fromDt - duration;

        var currentOrders = await db.Orders.AsNoTracking()
            .Where(o => o.CreatedAt >= fromDt && o.CreatedAt < toDt)
            .Select(o => new
            {
                Id = o.Id,
                o.Status,
                o.PaymentMethod,
                o.PaymentStatus,
                o.CreatedAt,
                TotalAmount = EF.Property<decimal>(o, Order.TotalFieldName)
            })
            .ToListAsync(cancellationToken);

        var currentPaidIds = currentOrders
            .Where(o => o.PaymentStatus is PaymentStatus.Captured or PaymentStatus.Refunded)
            .Select(o => o.Id)
            .ToArray();

        var currentLines = currentPaidIds.Length == 0
            ? []
            : await db.OrderItems.AsNoTracking()
                .Where(i => currentPaidIds.Contains(i.OrderId))
                .Select(i => new
                {
                    OrderId = i.OrderId,
                    i.ProductId,
                    i.ProductName,
                    i.ProductSku,
                    i.CategoryId,
                    i.CategoryName,
                    i.Quantity,
                    LineTotal = EF.Property<decimal>(i, OrderItem.LineTotalFieldName)
                })
                .ToListAsync(cancellationToken);

        var prevPaidIds = await db.Orders.AsNoTracking()
            .Where(o => o.CreatedAt >= prevFromDt && o.CreatedAt < fromDt &&
                        (o.PaymentStatus == PaymentStatus.Captured || o.PaymentStatus == PaymentStatus.Refunded))
            .Select(o => o.Id)
            .ToListAsync(cancellationToken);

        var prevLines = prevPaidIds.Count == 0
            ? []
            : await db.OrderItems.AsNoTracking()
                .Where(i => prevPaidIds.Contains(i.OrderId))
                .Select(i => new
                {
                    i.ProductId,
                    i.Quantity,
                    LineTotal = EF.Property<decimal>(i, OrderItem.LineTotalFieldName)
                })
                .ToListAsync(cancellationToken);

        var prevByProduct = prevLines
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => (Units: g.Sum(x => x.Quantity), Revenue: g.Sum(x => x.LineTotal)));

        var statusBreakdown = currentOrders
            .GroupBy(o => o.Status.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var dailyMap = new Dictionary<DateOnly, (int Orders, int PaidOrders, decimal BookedRev)>();
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(fromDt, storeTimeZone).Date;
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(toDt.AddTicks(-1), storeTimeZone).Date;
        for (var d = startLocal; d <= endLocal; d = d.AddDays(1))
            dailyMap[DateOnly.FromDateTime(d)] = (0, 0, 0m);

        foreach (var o in currentOrders)
        {
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(o.CreatedAt, DateTimeKind.Utc), storeTimeZone));
            var cur = dailyMap.GetValueOrDefault(localDate);
            var isPaid = o.PaymentStatus is PaymentStatus.Captured or PaymentStatus.Refunded;
            dailyMap[localDate] = (cur.Orders + 1, cur.PaidOrders + (isPaid ? 1 : 0), cur.BookedRev + (isPaid ? o.TotalAmount : 0m));
        }

        var dailySeries = dailyMap
            .OrderBy(kv => kv.Key)
            .Select(kv => new OrdersDailyPointDto(kv.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), kv.Value.Orders, kv.Value.PaidOrders, kv.Value.BookedRev))
            .ToArray();

        var productMetrics = currentLines
            .GroupBy(l => l.ProductId)
            .Select(g =>
            {
                var first = g.First();
                var prev = prevByProduct.GetValueOrDefault(g.Key);
                return new ProductSalesMetricDto(
                    g.Key,
                    first.ProductName,
                    first.ProductSku,
                    first.CategoryId,
                    string.IsNullOrWhiteSpace(first.CategoryName) ? "Unknown" : first.CategoryName!,
                    g.Sum(x => x.Quantity),
                    g.Select(x => x.OrderId).Distinct().Count(),
                    g.Sum(x => x.LineTotal),
                    prev.Units,
                    prev.Revenue);
            })
            .ToArray();

        var topProducts = productMetrics
            .OrderByDescending(p => p.BookedRevenue)
            .ThenByDescending(p => p.UnitsSold)
            .Take(20)
            .ToArray();

        var hasPrevHistory = prevPaidIds.Count > 0;
        var decliningProducts = hasPrevHistory
            ? productMetrics
                .Where(p => p.PreviousUnitsSold > 0 && p.UnitsSold < p.PreviousUnitsSold)
                .OrderBy(p => p.UnitsSold - p.PreviousUnitsSold)
                .Take(10)
                .ToArray()
            : [];

        var topCategories = currentLines
            .GroupBy(l => (l.CategoryId, Name: string.IsNullOrWhiteSpace(l.CategoryName) ? "Unknown" : l.CategoryName!))
            .Select(g => new CategorySalesMetricDto(
                g.Key.CategoryId,
                g.Key.Name,
                !g.Key.CategoryId.HasValue,
                g.Sum(x => x.Quantity),
                g.Select(x => x.OrderId).Distinct().Count(),
                g.Sum(x => x.LineTotal)))
            .OrderByDescending(c => c.BookedRevenue)
            .ThenByDescending(c => c.UnitsSold)
            .ToArray();

        var unitsByProduct = productMetrics.ToDictionary(p => p.ProductId, p => p.UnitsSold);
        var unassignedCategoryLines = currentLines.Count(l => !l.CategoryId.HasValue);

        return new OrdersPeriodAnalyticsDto(
            fromUtc,
            toUtc,
            currentOrders.Count,
            currentOrders.Count(o => o.PaymentStatus == PaymentStatus.Captured),
            currentOrders.Count(o => o.Status == OrderStatus.PendingPayment),
            currentOrders.Count(o => o.Status == OrderStatus.Cancelled),
            currentOrders.Count(o => o.Status == OrderStatus.Refunded),
            currentOrders.Count(o => o.Status == OrderStatus.PaymentFailed),
            currentOrders.Where(o => o.PaymentStatus is PaymentStatus.Captured or PaymentStatus.Refunded).Sum(o => o.TotalAmount),
            statusBreakdown,
            dailySeries,
            topProducts,
            decliningProducts,
            topCategories,
            unitsByProduct,
            unassignedCategoryLines,
            hasPrevHistory);
    }

    public async Task<IReadOnlyDictionary<string, CustomerOrderMetricsDto>> GetCustomerMetricsAsync(
        IReadOnlyCollection<string> customerIds,
        CancellationToken cancellationToken = default)
    {
        if (customerIds.Count == 0)
            return new Dictionary<string, CustomerOrderMetricsDto>(StringComparer.Ordinal);

        var typedIds = customerIds.Distinct(StringComparer.Ordinal).Select(CustomerId.From).ToArray();
        var rows = await db.Orders.AsNoTracking()
            .Where(o => typedIds.Contains(o.CustomerId))
            .Select(o => new
            {
                o.CustomerId,
                o.Status,
                o.PaymentStatus,
                o.CreatedAt,
                TotalAmount = EF.Property<decimal>(o, Order.TotalFieldName)
            })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.CustomerId.Value, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var paid = g.Where(x => x.PaymentStatus == PaymentStatus.Captured).ToArray();
                    return new CustomerOrderMetricsDto(
                        g.Key,
                        g.Count(),
                        paid.Length,
                        paid.Sum(x => x.TotalAmount),
                        DateTime.SpecifyKind(g.Max(x => x.CreatedAt), DateTimeKind.Utc));
                },
                StringComparer.Ordinal);
    }

    public Task<OrdersPagedResult<AdminOrderListItemDto>> ListForCustomerAsync(
        string customerId,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        ListAsync(new AdminOrderListFilter(Page: page, PageSize: pageSize, CustomerId: customerId), cancellationToken);

    private IReadOnlyList<string> ComputeAttentionReasons(
        OrderStatus status,
        PaymentMethod paymentMethod,
        PaymentStatus paymentStatus,
        DateTime createdAt,
        DateTime? paidAt,
        DateTime? processingStartedAt,
        DateTime? shippedAt,
        bool hasPendingFollowUp,
        DateTime nowUtc)
    {
        var reasons = new List<string>();
        if (status == OrderStatus.Paid && paymentStatus == PaymentStatus.Captured)
        {
            reasons.Add("paid_ready_to_process");
            if (paidAt.HasValue && paidAt.Value <= nowUtc.AddHours(-options.PaidOverdueHours))
                reasons.Add("paid_overdue");
        }
        if (paymentMethod == PaymentMethod.CashOnDelivery && status == OrderStatus.PendingPayment && paymentStatus == PaymentStatus.Pending)
            reasons.Add("cod_ready_to_process");
        if (paymentMethod == PaymentMethod.CashOnDelivery && status == OrderStatus.Delivered && paymentStatus == PaymentStatus.Pending)
            reasons.Add("cod_awaiting_cash_collection");
        if (status == OrderStatus.Processing && processingStartedAt.HasValue && processingStartedAt.Value <= nowUtc.AddHours(-options.ProcessingOverdueHours))
            reasons.Add("processing_overdue");
        if (status == OrderStatus.Shipped && shippedAt.HasValue && shippedAt.Value <= nowUtc.AddDays(-options.ShippedOverdueDays))
            reasons.Add("shipped_overdue");
        if (hasPendingFollowUp)
            reasons.Add("pending_follow_up");
        if (status == OrderStatus.PaymentFailed && createdAt >= nowUtc.AddDays(-7))
            reasons.Add("payment_failed");
        return reasons;
    }

    private static IReadOnlyList<string> ComputePermittedActions(
        Order order,
        IReadOnlyList<OrderShipment> shipments,
        IReadOnlyDictionary<Guid, int> returnedByItemId,
        IReadOnlyList<OrderPendingFollowUp> followUps)
    {
        var actions = new List<string> { "add_note" };
        if (order.Status == OrderStatus.PendingPayment ||
            (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
             order.Status == OrderStatus.Processing &&
             order.PaymentStatus == PaymentStatus.Pending &&
             shipments.All(s => s.Status == "Pending")))
        {
            actions.Add("cancel");
        }
        if ((order.Status == OrderStatus.Paid && order.PaymentStatus == PaymentStatus.Captured) ||
            (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
             order.Status == OrderStatus.PendingPayment &&
             order.PaymentStatus == PaymentStatus.Pending))
        {
            actions.Add("process");
        }
        if (order.Status == OrderStatus.Processing && shipments.Any(s => s.Status == "Pending"))
            actions.Add("dispatch_shipment");
        if (order.Status is OrderStatus.Processing or OrderStatus.Shipped && shipments.Any(s => s.Status == "Dispatched"))
            actions.Add("deliver_shipment");
        if (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
            order.Status == OrderStatus.Delivered &&
            order.PaymentStatus == PaymentStatus.Pending)
        {
            actions.Add("confirm_cod_payment");
        }
        if (order.PaymentMethod == PaymentMethod.Stripe &&
            order.Status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered &&
            order.PaymentStatus == PaymentStatus.Captured &&
            !string.IsNullOrWhiteSpace(order.PaymentIntentId))
        {
            actions.Add("refund");
        }
        if (order.Status is OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Refunded &&
            order.Items.Any(i => i.Quantity > returnedByItemId.GetValueOrDefault(i.Id.Value, 0)))
        {
            actions.Add("record_return");
        }
        if (followUps.Any(f => f.Status != "Succeeded"))
            actions.Add("retry_followup");
        return actions;
    }

    private static IReadOnlyList<AdminOrderTimelineEventDto> BuildTimelineWithOrderMilestones(
        Order order,
        IReadOnlyList<OrderTimelineEvent> persisted)
    {
        var list = new List<AdminOrderTimelineEventDto>();
        if (!persisted.Any(e => e.EventType == "orders.created"))
        {
            list.Add(new AdminOrderTimelineEventDto(
                Guid.Empty, order.Id.Value, "orders.created", null, OrderStatus.PendingPayment.ToString(),
                $"Order {order.OrderNumber.Value} placed.", order.CustomerId.Value, "Customer",
                DateTime.SpecifyKind(order.CreatedAt, DateTimeKind.Utc)));
        }
        if (order.PaidAt.HasValue &&
            !persisted.Any(e => e.EventType is "orders.paid" or "orders.cod_payment_confirmed"))
        {
            list.Add(new AdminOrderTimelineEventDto(
                Guid.Empty, order.Id.Value, "orders.paid", OrderStatus.PendingPayment.ToString(), OrderStatus.Paid.ToString(),
                $"Payment captured ({order.TotalAmount.Amount:F2} {order.Currency.Code}).", null, "Payment Gateway",
                DateTime.SpecifyKind(order.PaidAt.Value, DateTimeKind.Utc)));
        }
        list.AddRange(persisted.Select(t => new AdminOrderTimelineEventDto(
            t.Id, t.OrderId, t.EventType, t.FromStatus, t.ToStatus, t.Summary,
            t.ActorId, t.ActorDisplayName, DateTime.SpecifyKind(t.OccurredAtUtc, DateTimeKind.Utc))));
        return list.OrderBy(t => t.OccurredAtUtc).ToArray();
    }

    private bool MatchesOrderVersion(Order order, string? expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) return true;
        var current = db.Entry(order).Property<byte[]>("RowVersion").CurrentValue;
        return current is { Length: > 0 } && string.Equals(Convert.ToBase64String(current), expectedVersion.Trim().Trim('"'), StringComparison.Ordinal);
    }

    private static bool MatchesShipmentVersion(OrderShipment shipment, string? expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) return true;
        return shipment.RowVersion is { Length: > 0 } &&
               string.Equals(Convert.ToBase64String(shipment.RowVersion), expectedVersion.Trim().Trim('"'), StringComparison.Ordinal);
    }

    private async Task<string?> TryReleaseOrRestockReservationAsync(
        Guid orderId,
        Guid reservationId,
        string reason,
        string actorId,
        CancellationToken ct)
    {
        try
        {
            var res = await inventoryReservations.ReleaseReservationAsync(reservationId, reason, actorId, ct);
            if (res.IsSuccess || res.Errors.Any(e => e.Code is "inventory.reservation_already_released" or "inventory.reservation_expired"))
                return null;

            if (res.Errors.Any(e => e.Code == "inventory.reservation_already_fulfilled") && inventoryReturns is not null)
            {
                var reservations = await inventoryReservations.GetReservationsByOrderAsync(orderId, ct);
                if (!reservations.IsSuccess)
                    return string.Join("; ", reservations.Errors.Select(e => $"{e.Code}: {e.Message}"));

                var fulfilled = reservations.Value.FirstOrDefault(r => r.Id == reservationId) ??
                                reservations.Value.FirstOrDefault(r => r.FulfilledAt.HasValue);
                if (fulfilled is null)
                    return null;

                var restockErrors = new List<string>();
                foreach (var item in fulfilled.Items)
                {
                    var restock = await inventoryReturns.RestockReturnedLineAsync(
                        new RestockReturnLineRequest(
                            ReturnOperationId: item.Id,
                            OrderId: orderId,
                            ProductId: item.ProductId,
                            ProductVariantId: item.ProductVariantId,
                            DestinationWarehouseId: item.WarehouseId,
                            SellableQuantity: item.Quantity,
                            Reason: $"Order cancelled: {reason}",
                            ActorId: actorId),
                        ct);
                    if (!restock.IsSuccess)
                        restockErrors.Add(string.Join("; ", restock.Errors.Select(e => $"{e.Code}: {e.Message}")));
                }

                return restockErrors.Count == 0 ? null : string.Join("; ", restockErrors);
            }

            return string.Join("; ", res.Errors.Select(e => $"{e.Code}: {e.Message}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    private async Task<string?> TryCancelCodPaymentAsync(Guid orderId, string? paymentReference, string reason, CancellationToken ct)
    {
        if (paymentsService is null)
            return null;

        try
        {
            var res = await paymentsService.CancelOrderPaymentAsync(orderId, paymentReference, $"Order cancelled: {reason}", ct);
            return res.IsSuccess ? null : string.Join("; ", res.Errors.Select(e => $"{e.Code}: {e.Message}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    private async Task<string?> TryReleaseReservationAsync(Guid reservationId, string reason, string actorId, CancellationToken ct)
    {
        try
        {
            var res = await inventoryReservations.ReleaseReservationAsync(reservationId, reason, actorId, ct);
            if (res.IsSuccess || res.Errors.Any(e => e.Code is "inventory.reservation_already_released" or "inventory.reservation_expired"))
                return null;
            return string.Join("; ", res.Errors.Select(e => $"{e.Code}: {e.Message}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    private async Task<string?> TryCancelPaymentAsync(Guid orderId, string paymentIntentId, CancellationToken ct)
    {
        try
        {
            var res = await paymentGateway.CancelPaymentIntentAsync(orderId, paymentIntentId, ct);
            return res.IsSuccess ? null : string.Join("; ", res.Errors.Select(e => $"{e.Code}: {e.Message}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    private static AdminOrderShipmentDto MapShipment(OrderShipment s)
    {
        IReadOnlyList<ShipmentLineItemDto> items;
        try
        {
            items = JsonSerializer.Deserialize<ShipmentLineItemDto[]>(s.ItemsJson, JsonOptions) ?? [];
        }
        catch
        {
            items = [];
        }
        return new AdminOrderShipmentDto(
            s.Id, s.OrderId, s.WarehouseId, s.WarehouseCode, s.WarehouseName, s.Status,
            s.Carrier, s.TrackingNumber, s.UntrackedReason,
            ToUtc(s.DispatchedAtUtc), s.DispatchedByActorId,
            ToUtc(s.DeliveredAtUtc), s.DeliveredByActorId,
            items,
            s.RowVersion is { Length: > 0 } ? Convert.ToBase64String(s.RowVersion) : string.Empty);
    }

    private static AdminOrderReturnDto MapReturn(OrderReturn r) => new(
        r.Id, r.OrderId, r.Reason, r.IdempotencyKey, r.ActorId, r.ActorDisplayName,
        DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc),
        r.Items.Select(i => new AdminOrderReturnItemDto(
            i.Id, i.OrderItemId, i.ProductId, i.ProductVariantId, i.ProductName, i.EffectiveSku,
            i.Quantity, i.Condition, i.DestinationWarehouseId, i.Restocked, i.RestockMovementId, i.RestockError)).ToArray());

    private static OrderAddressDto MapAddress(Address address) => new(
        address.RecipientName, address.Line1, address.Line2, address.City,
        address.StateOrProvince, address.PostalCode, address.Country, address.Phone);

    private static DateTime? ToUtc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
