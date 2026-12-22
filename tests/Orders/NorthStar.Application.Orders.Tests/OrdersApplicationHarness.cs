using System.Text.Json;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Cart.Contracts;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;
using NorthStar.Infrastructure.Orders.Payments;

namespace NorthStar.Application.Orders.Tests;

internal sealed class OrdersApplicationHarness : IAsyncDisposable
{
    public const string WebhookSecret = "test-webhook-secret-123456";

    private readonly ServiceProvider _provider;

    public OrdersApplicationHarness(OrdersOptions? options = null)
    {
        Time = new MutableTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        Cart = new FakeCartCheckoutService();
        Catalog = new FakeOrderProductCatalog();
        InventoryAvailability = new FakeInventoryAvailabilityService();
        InventoryReservations = new FakeInventoryReservationService(Time);
        OrdersStore = new InMemoryOrdersStore();
        IdempotencyStore = new InMemoryCheckoutIdempotencyStore(OrdersStore);
        ProcessedEvents = new InMemoryProcessedPaymentEventStore(OrdersStore);
        PaymentGateway = new FakePaymentGateway(new PaymentGatewayOptions { WebhookSecret = WebhookSecret, WebhookToleranceSeconds = 300 });

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Time);
        services.AddOrdersApplication(options ?? new OrdersOptions());
        services.AddSingleton<ICartCheckoutService>(Cart);
        services.AddSingleton<IOrderProductCatalog>(Catalog);
        services.AddSingleton<IInventoryAvailabilityService>(InventoryAvailability);
        services.AddSingleton<IInventoryReservationService>(InventoryReservations);
        services.AddSingleton<IOrderRepository>(OrdersStore);
        services.AddSingleton<IOrderReadRepository>(OrdersStore);
        services.AddSingleton<IOrdersUnitOfWork>(OrdersStore);
        services.AddSingleton<ICheckoutIdempotencyStore>(IdempotencyStore);
        services.AddSingleton<IProcessedPaymentEventStore>(ProcessedEvents);
        services.AddSingleton<IPaymentGateway>(PaymentGateway);

        _provider = services.BuildServiceProvider();
    }

    public MutableTimeProvider Time { get; }
    public FakeCartCheckoutService Cart { get; }
    public FakeOrderProductCatalog Catalog { get; }
    public FakeInventoryAvailabilityService InventoryAvailability { get; }
    public FakeInventoryReservationService InventoryReservations { get; }
    public InMemoryOrdersStore OrdersStore { get; }
    public InMemoryCheckoutIdempotencyStore IdempotencyStore { get; }
    public InMemoryProcessedPaymentEventStore ProcessedEvents { get; }
    public FakePaymentGateway PaymentGateway { get; }

    public ISender Sender => _provider.GetRequiredService<ISender>();
    public IPublisher Publisher => _provider.GetRequiredService<IPublisher>();

    public static CheckoutAddressInput DefaultAddress() => new(
        "Jane Doe", "123 Nile St", "Apt 5", "Cairo", "Cairo", "11511", "Egypt", "+201000000000");

    public (Guid ProductId, Guid VariantId) SeedProductInCart(
        string customerId = "customer-1",
        decimal catalogPrice = 60m,
        decimal? cartCachedPrice = null,
        int quantity = 2,
        int availableStock = 10,
        bool productActive = true,
        bool variantActive = true,
        int? maxSingleWarehouseAvailable = null)
    {
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        Catalog.Products[productId] = new OrderCatalogProduct(
            productId,
            "Wool Coat",
            "COAT-01",
            "https://cdn.example.com/coat.jpg",
            productActive,
            [new OrderCatalogOffer(variantId, "COAT-01-L-BLK", "L", "Black", catalogPrice, variantActive)]);

        InventoryAvailability.Stock[new ProductStockKey(productId, variantId)] =
            new ProductStockAvailability(productId, variantId, availableStock, 0, availableStock, availableStock > 0, maxSingleWarehouseAvailable);

        Cart.AddItem(customerId, productId, variantId, quantity, cartCachedPrice ?? catalogPrice);
        return (productId, variantId);
    }

    public (string Payload, string Signature, string Timestamp) SignWebhook(
        string eventId,
        string eventType,
        Guid orderId,
        string paymentIntentId,
        decimal? amount = null,
        string? currency = "USD",
        string? failureReason = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            eventId,
            eventType,
            orderId,
            paymentIntentId,
            amount,
            currency,
            failureReason,
            occurredAt = Time.GetUtcNow().UtcDateTime
        });

        var timestamp = Time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = SimulatedPaymentGateway.ComputeSignature(payload, timestamp, WebhookSecret);
        return (payload, signature, timestamp);
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

internal sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
{
    private DateTimeOffset _now = initial;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

internal sealed class FakeCartCheckoutService : ICartCheckoutService
{
    private readonly Dictionary<string, List<CheckoutCartItem>> _carts = new(StringComparer.Ordinal);
    public int ClearCalls { get; private set; }

    public void AddItem(string userId, Guid productId, Guid? variantId, int quantity, decimal cachedUnitPrice)
    {
        if (!_carts.TryGetValue(userId, out var list))
        {
            list = [];
            _carts[userId] = list;
        }
        list.Add(new CheckoutCartItem(Guid.NewGuid(), productId, variantId, quantity, cachedUnitPrice));
    }

    public int CountItems(string userId) => _carts.TryGetValue(userId, out var list) ? list.Count : 0;

    public Task<CheckoutCartSnapshot> GetCartSnapshotAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(new CheckoutCartSnapshot(
            Guid.NewGuid(),
            _carts.TryGetValue(userId, out var list) ? list.ToArray() : []));

    public Task<Result<bool>> ClearCartAsync(string userId, CancellationToken cancellationToken)
    {
        ClearCalls++;
        _carts.Remove(userId);
        return Task.FromResult(Result<bool>.Success(true));
    }
}

internal sealed class FakeOrderProductCatalog : IOrderProductCatalog
{
    public Dictionary<Guid, OrderCatalogProduct> Products { get; } = [];

    public Task<IReadOnlyDictionary<Guid, OrderCatalogProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, OrderCatalogProduct> found = Products
            .Where(kvp => productIds.Contains(kvp.Key))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        return Task.FromResult(found);
    }
}

internal sealed class FakeInventoryAvailabilityService : IInventoryAvailabilityService
{
    public Dictionary<ProductStockKey, ProductStockAvailability> Stock { get; } = [];

    public Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<ProductStockKey, ProductStockAvailability> found = Stock
            .Where(kvp => productIds.Contains(kvp.Key.ProductId))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        return Task.FromResult(found);
    }

    public Task<ProductAvailabilityDto> GetProductAvailabilityAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProductAvailabilityDto(productId, 0, false, []));
}

internal sealed class FakeInventoryReservationService(TimeProvider timeProvider) : IInventoryReservationService
{
    public Dictionary<Guid, ReservationDto> Reservations { get; } = [];
    public bool FailReserveWithInsufficientStock { get; set; }
    public bool FailFulfillWithExpired { get; set; }
    public int ReserveCalls { get; private set; }
    public int FulfillCalls { get; private set; }
    public int ReleaseCalls { get; private set; }
    public List<Guid> ReleasedReservationIds { get; } = [];
    public Action<ReservationDto>? OnAfterFulfill { get; set; }

    public Task<Result<ReservationDto>> ReserveForOrderAsync(ReserveOrderStockRequest request, CancellationToken cancellationToken)
    {
        ReserveCalls++;
        if (FailReserveWithInsufficientStock)
        {
            return Task.FromResult(Result<ReservationDto>.Failure(
                Error.Conflict("inventory.insufficient_stock", "Insufficient stock.")));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var id = Guid.NewGuid();
        var dto = new ReservationDto(
            id,
            request.OrderId,
            ReservationStatus.Active,
            request.ActorId,
            now,
            now.Add(request.TimeToLive ?? TimeSpan.FromMinutes(15)),
            null,
            null,
            null,
            null,
            request.Items.Select(i => new ReservationItemDto(Guid.NewGuid(), Guid.NewGuid(), i.ProductId, i.ProductVariantId, Guid.NewGuid(), "WH-1", i.Quantity)).ToArray());

        Reservations[id] = dto;
        return Task.FromResult(Result<ReservationDto>.Success(dto));
    }

    public Task<Result<ReservationDto>> FulfillReservationAsync(Guid reservationId, string actorId, CancellationToken cancellationToken)
    {
        FulfillCalls++;
        if (FailFulfillWithExpired)
        {
            return Task.FromResult(Result<ReservationDto>.Failure(
                Error.Conflict("inventory.reservation_expired", "Reservation expired.")));
        }

        if (!Reservations.TryGetValue(reservationId, out var dto))
            return Task.FromResult(Result<ReservationDto>.Failure(new Error("inventory.reservation_not_found", "Not found.", ErrorKind.NotFound)));

        var updated = dto with { Status = ReservationStatus.Fulfilled, FulfilledAt = timeProvider.GetUtcNow().UtcDateTime };
        Reservations[reservationId] = updated;
        OnAfterFulfill?.Invoke(updated);
        return Task.FromResult(Result<ReservationDto>.Success(updated));
    }

    public Task<Result<ReservationDto>> ReleaseReservationAsync(Guid reservationId, string reason, string actorId, CancellationToken cancellationToken)
    {
        ReleaseCalls++;
        ReleasedReservationIds.Add(reservationId);
        if (!Reservations.TryGetValue(reservationId, out var dto))
            return Task.FromResult(Result<ReservationDto>.Failure(new Error("inventory.reservation_not_found", "Not found.", ErrorKind.NotFound)));

        var updated = dto with { Status = ReservationStatus.Released, ReleasedAt = timeProvider.GetUtcNow().UtcDateTime, ReleaseReason = reason };
        Reservations[reservationId] = updated;
        return Task.FromResult(Result<ReservationDto>.Success(updated));
    }

    public Task<Result<IReadOnlyList<ReservationDto>>> GetReservationsByOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ReservationDto> list = Reservations.Values.Where(r => r.OrderId == orderId).ToArray();
        return Task.FromResult(Result<IReadOnlyList<ReservationDto>>.Success(list));
    }
}

internal sealed class InMemoryOrdersStore : IOrderRepository, IOrderReadRepository, IOrdersUnitOfWork
{
    public Dictionary<Guid, Order> Orders { get; } = [];
    public bool FailNextCommit { get; set; }
    public int? FailOnCommitAttempt { get; set; }
    private int _commitCounter;
    private readonly List<Order> _stagedAdds = [];
    private readonly List<Action> _stagedCommitActions = [];
    private readonly List<Action> _stagedRollbackActions = [];

    public void RegisterTransactionCallbacks(Action onCommit, Action? onRollback = null)
    {
        _stagedCommitActions.Add(onCommit);
        if (onRollback is not null)
            _stagedRollbackActions.Add(onRollback);
    }

    public Task BeginAsync(CancellationToken cancellationToken)
    {
        _stagedAdds.Clear();
        _stagedCommitActions.Clear();
        _stagedRollbackActions.Clear();
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        _commitCounter++;
        if (FailNextCommit || (FailOnCommitAttempt.HasValue && _commitCounter == FailOnCommitAttempt.Value))
        {
            FailNextCommit = false;
            ClearStaged();
            throw new OrdersConcurrencyConflictException("Simulated commit failure.", new InvalidOperationException());
        }

        foreach (var callback in _stagedCommitActions)
            callback();

        foreach (var added in _stagedAdds)
            Orders[added.Id.Value] = added;

        ClearStaged();
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        foreach (var callback in _stagedRollbackActions)
            callback();

        ClearStaged();
        return Task.CompletedTask;
    }

    private void ClearStaged()
    {
        _stagedAdds.Clear();
        _stagedCommitActions.Clear();
        _stagedRollbackActions.Clear();
    }

    public void Add(Order order) => _stagedAdds.Add(order);

    public Task<Order?> GetForUpdateAsync(OrderId id, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.GetValueOrDefault(id.Value));

    public Task<Order?> GetByPaymentIntentForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.Values.FirstOrDefault(o => o.PaymentIntentId == paymentIntentId));

    public Task<Order?> GetByReservationForUpdateAsync(Guid reservationId, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.Values.FirstOrDefault(o => o.ReservationId == reservationId));

    public Task<OrderDetailsDto?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.TryGetValue(orderId, out var order) ? MapDetails(order) : null);

    public Task<OrdersPagedResult<OrderSummaryDto>> ListCustomerOrdersAsync(CustomerOrderSearch search, CancellationToken cancellationToken)
    {
        var query = Orders.Values.Where(o => o.CustomerId.Value == search.CustomerId);
        if (search.Status.HasValue) query = query.Where(o => o.Status == search.Status.Value);
        return Task.FromResult(Paginate(query, search.Page, search.PageSize));
    }

    public Task<OrdersPagedResult<OrderSummaryDto>> ListAdminOrdersAsync(AdminOrderSearch search, CancellationToken cancellationToken)
    {
        var query = Orders.Values.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(search.CustomerId)) query = query.Where(o => o.CustomerId.Value == search.CustomerId);
        if (search.Status.HasValue) query = query.Where(o => o.Status == search.Status.Value);
        if (!string.IsNullOrWhiteSpace(search.OrderNumber)) query = query.Where(o => o.OrderNumber.Value.Equals(search.OrderNumber, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(Paginate(query, search.Page, search.PageSize));
    }

    private static OrdersPagedResult<OrderSummaryDto> Paginate(IEnumerable<Order> query, int page, int pageSize)
    {
        var ordered = query.OrderByDescending(o => o.CreatedAt).ToArray();
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(o => new OrderSummaryDto(
            o.Id.Value, o.OrderNumber.Value, o.CustomerId.Value, o.Status, o.PaymentStatus,
            o.Items.Sum(i => i.Quantity), o.Subtotal.Amount, o.DiscountAmount.Amount, o.ShippingCost.Amount,
            o.TaxAmount.Amount, o.TotalAmount.Amount, o.Currency.Code,
            o.CreatedAt, o.PaidAt, o.ShippedAt, o.DeliveredAt, o.CancelledAt, o.RefundedAt)).ToArray();
        return new OrdersPagedResult<OrderSummaryDto>(items, page, pageSize, ordered.Length);
    }

    private static OrderDetailsDto MapDetails(Order o) => new(
        o.Id.Value, o.OrderNumber.Value, o.CustomerId.Value, o.Status, o.PaymentStatus,
        new OrderAddressDto(o.ShippingAddress.RecipientName, o.ShippingAddress.Line1, o.ShippingAddress.Line2,
            o.ShippingAddress.City, o.ShippingAddress.StateOrProvince, o.ShippingAddress.PostalCode,
            o.ShippingAddress.Country, o.ShippingAddress.Phone),
        o.BillingAddress is null ? null : new OrderAddressDto(o.BillingAddress.RecipientName, o.BillingAddress.Line1,
            o.BillingAddress.Line2, o.BillingAddress.City, o.BillingAddress.StateOrProvince,
            o.BillingAddress.PostalCode, o.BillingAddress.Country, o.BillingAddress.Phone),
        o.ShippingMethodCode, o.ShippingMethodName, o.CouponCode,
        o.Subtotal.Amount, o.DiscountAmount.Amount, o.ShippingCost.Amount, o.TaxAmount.Amount, o.TotalAmount.Amount,
        o.Currency.Code, o.ReservationId, o.ReservationExpiresAt, o.PaymentProvider, o.PaymentIntentId,
        o.PaymentFailureReason, o.CancellationReason, o.RefundReason, o.ShippingCarrier, o.ShippingTrackingNumber,
        o.CreatedAt, o.UpdatedAt, o.PaidAt, o.ProcessingStartedAt, o.ShippedAt, o.DeliveredAt, o.CancelledAt, o.RefundedAt,
        o.Items.Select(i => new OrderItemDto(i.Id.Value, i.ProductId, i.ProductVariantId, i.ProductName,
            i.ProductSku, i.VariantSku, i.VariantSku ?? i.ProductSku, i.Size, i.Color, i.ImageUrl,
            i.UnitPrice.Amount, i.Quantity, i.LineTotal.Amount, i.Currency.Code)).ToArray());
}

internal sealed class InMemoryCheckoutIdempotencyStore(InMemoryOrdersStore ordersStore) : ICheckoutIdempotencyStore
{
    private readonly Dictionary<(string CustomerId, string Key), CheckoutIdempotencyRecordDto> _records = [];
    public bool IgnoreNextMarkFailed { get; set; }

    public void SeedRecord(CheckoutIdempotencyRecordDto record) =>
        _records[(record.CustomerId, record.IdempotencyKey)] = record;

    public CheckoutIdempotencyRecordDto? GetRecord(string customerId, string key) =>
        _records.GetValueOrDefault((customerId, key));

    public Task<IdempotencyClaimResult> TryAcquireAsync(
        string customerId,
        string idempotencyKey,
        string requestHash,
        DateTime utcNow,
        DateTime staleInProgressBeforeUtc,
        DateTime expiresAt,
        CancellationToken cancellationToken)
    {
        var composite = (customerId, idempotencyKey);
        if (!_records.TryGetValue(composite, out var existing))
        {
            _records[composite] = new CheckoutIdempotencyRecordDto(
                Guid.NewGuid(), customerId, idempotencyKey, requestHash, CheckoutIdempotencyStatus.InProgress,
                null, null, utcNow, null, expiresAt);
            return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired));
        }

        if (existing.Status == CheckoutIdempotencyStatus.Completed && existing.ExpiresAt <= utcNow)
        {
            _records[composite] = existing with
            {
                RequestHash = requestHash,
                Status = CheckoutIdempotencyStatus.InProgress,
                OrderId = null,
                ResponsePayload = null,
                UpdatedAt = utcNow,
                ExpiresAt = expiresAt
            };
            return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired));
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
            return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.HashMismatch, existing));

        if (existing.Status == CheckoutIdempotencyStatus.Completed)
            return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.Completed, existing));

        if (existing.Status == CheckoutIdempotencyStatus.InProgress)
        {
            var lastActivity = existing.UpdatedAt ?? existing.CreatedAt;
            if (lastActivity > staleInProgressBeforeUtc)
                return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.InProgress, existing));

            _records[composite] = existing with { Status = CheckoutIdempotencyStatus.InProgress, UpdatedAt = utcNow, ExpiresAt = expiresAt };
            return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired));
        }

        _records[composite] = existing with { Status = CheckoutIdempotencyStatus.InProgress, UpdatedAt = utcNow, ExpiresAt = expiresAt };
        return Task.FromResult(new IdempotencyClaimResult(IdempotencyClaimOutcome.Acquired));
    }

    public Task StageCompletedAsync(string customerId, string idempotencyKey, Guid orderId, string responsePayload, DateTime utcNow, CancellationToken cancellationToken)
    {
        ordersStore.RegisterTransactionCallbacks(() =>
        {
            var composite = (customerId, idempotencyKey);
            if (_records.TryGetValue(composite, out var existing))
                _records[composite] = existing with { Status = CheckoutIdempotencyStatus.Completed, OrderId = orderId, ResponsePayload = responsePayload, UpdatedAt = utcNow };
        });
        return Task.CompletedTask;
    }

    public Task MarkCompletedAsync(string customerId, string idempotencyKey, Guid orderId, string responsePayload, DateTime utcNow, CancellationToken cancellationToken)
    {
        var composite = (customerId, idempotencyKey);
        if (_records.TryGetValue(composite, out var existing))
            _records[composite] = existing with { Status = CheckoutIdempotencyStatus.Completed, OrderId = orderId, ResponsePayload = responsePayload, UpdatedAt = utcNow };
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(string customerId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken)
    {
        if (IgnoreNextMarkFailed)
        {
            IgnoreNextMarkFailed = false;
            return Task.CompletedTask;
        }

        var composite = (customerId, idempotencyKey);
        if (_records.TryGetValue(composite, out var existing) && existing.Status != CheckoutIdempotencyStatus.Completed)
            _records[composite] = existing with { Status = CheckoutIdempotencyStatus.Failed, UpdatedAt = utcNow };
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryProcessedPaymentEventStore(InMemoryOrdersStore ordersStore) : IProcessedPaymentEventStore
{
    private readonly HashSet<(string Provider, string EventId)> _events = [];
    public bool SimulateConcurrentInsertOnNextStageCommit { get; set; }

    public Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken) =>
        Task.FromResult(_events.Contains((provider, providerEventId)));

    public void Stage(string provider, string providerEventId, string eventType, Guid? orderId, DateTime processedAt)
    {
        ordersStore.RegisterTransactionCallbacks(() =>
        {
            if (SimulateConcurrentInsertOnNextStageCommit || !_events.Add((provider, providerEventId)))
            {
                SimulateConcurrentInsertOnNextStageCommit = false;
                throw new OrdersUniqueConstraintException(
                    OrdersUniqueConstraintKind.ProcessedPaymentEvent,
                    "Simulated duplicate processed payment event PK violation.",
                    new InvalidOperationException());
            }
        });
    }

    public Task<bool> TryRecordAsync(string provider, string providerEventId, string eventType, Guid? orderId, DateTime processedAt, CancellationToken cancellationToken) =>
        Task.FromResult(_events.Add((provider, providerEventId)));
}

internal sealed class FakePaymentGateway(PaymentGatewayOptions options) : IPaymentGateway
{
    private readonly SimulatedPaymentGateway _inner = new(options);

    public bool FailCreatePaymentIntent { get; set; }
    public bool FailRefund { get; set; }
    public int CreateIntentCalls { get; private set; }
    public int CancelIntentCalls { get; private set; }
    public int RefundCalls { get; private set; }

    public string ProviderName => _inner.ProviderName;

    public Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(CreatePaymentIntentRequest request, CancellationToken cancellationToken)
    {
        CreateIntentCalls++;
        if (FailCreatePaymentIntent)
            return Task.FromResult(Result<PaymentIntentResult>.Failure(OrdersErrors.PaymentInitiationFailed));
        return _inner.CreatePaymentIntentAsync(request, cancellationToken);
    }

    public Task<Result<bool>> CancelPaymentIntentAsync(string paymentIntentId, CancellationToken cancellationToken)
    {
        CancelIntentCalls++;
        return _inner.CancelPaymentIntentAsync(paymentIntentId, cancellationToken);
    }

    public Task<Result<RefundPaymentResult>> RefundAsync(RefundPaymentRequest request, CancellationToken cancellationToken)
    {
        RefundCalls++;
        if (FailRefund)
            return Task.FromResult(Result<RefundPaymentResult>.Failure(OrdersErrors.PaymentRefundFailed));
        return _inner.RefundAsync(request, cancellationToken);
    }

    public Result<VerifiedPaymentWebhookEvent> VerifyWebhook(string rawPayload, string? signatureHeader, string? timestampHeader, DateTime utcNow) =>
        _inner.VerifyWebhook(rawPayload, signatureHeader, timestampHeader, utcNow);
}
