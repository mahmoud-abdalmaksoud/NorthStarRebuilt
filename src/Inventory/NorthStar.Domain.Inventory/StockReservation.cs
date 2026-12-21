using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.Events;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

public sealed record StockReservationAllocation(
    InventoryItemId InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId WarehouseId,
    int Quantity);

/// <summary>
/// Aggregate root managing the lifecycle of an atomic, multi-line inventory reservation for an order.
/// Allowed transitions: Active -> Fulfilled | Released | Expired. All terminal states are immutable.
/// </summary>
public sealed class StockReservation : InventoryAggregateRoot
{
    private readonly List<StockReservationItem> _items = [];

    private StockReservation()
    {
    }

    private StockReservation(
        StockReservationId id,
        Guid orderId,
        IReadOnlyCollection<StockReservationAllocation> allocations,
        StockActor createdBy,
        DateTime utcNow,
        DateTime expiresAt)
    {
        if (orderId == Guid.Empty)
            throw new ArgumentException("An order ID cannot be empty.", nameof(orderId));
        ArgumentNullException.ThrowIfNull(allocations);
        if (allocations.Count == 0)
            throw new ArgumentException("A stock reservation must contain at least one item.", nameof(allocations));

        var normalizedNow = EnsureUtc(utcNow);
        var normalizedExpiresAt = EnsureUtc(expiresAt);
        if (normalizedExpiresAt <= normalizedNow)
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "Reservation expiration must be later than creation time.");

        Id = StockReservationId.From(id.Value);
        OrderId = orderId;
        Status = ReservationStatus.Active;
        CreatedBy = StockActor.From(createdBy.Value);
        CreatedAt = normalizedNow;
        ExpiresAt = normalizedExpiresAt;

        var seenInventoryItems = new HashSet<InventoryItemId>();
        foreach (var allocation in allocations)
        {
            ArgumentNullException.ThrowIfNull(allocation);
            var itemId = InventoryItemId.From(allocation.InventoryItemId.Value);
            if (!seenInventoryItems.Add(itemId))
                throw new InvalidOperationException("A reservation cannot contain duplicate lines for the same inventory item.");

            _items.Add(new StockReservationItem(
                StockReservationItemId.New(),
                Id,
                itemId,
                allocation.ProductId,
                allocation.ProductVariantId,
                allocation.WarehouseId,
                allocation.Quantity));
        }

        RaiseDomainEvent(new StockReservedDomainEvent(Id, OrderId, ExpiresAt, normalizedNow));
    }

    public StockReservationId Id { get; private set; }
    public Guid OrderId { get; private set; }
    public ReservationStatus Status { get; private set; }
    public StockActor CreatedBy { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? ReleasedAt { get; private set; }
    public DateTime? FulfilledAt { get; private set; }
    public DateTime? ExpiredAt { get; private set; }
    public string? ReleaseReason { get; private set; }
    public IReadOnlyList<StockReservationItem> Items => _items.AsReadOnly();

    public static StockReservation Create(
        StockReservationId id,
        Guid orderId,
        IReadOnlyCollection<StockReservationAllocation> allocations,
        StockActor createdBy,
        DateTime utcNow,
        DateTime expiresAt) =>
        new(id, orderId, allocations, createdBy, utcNow, expiresAt);

    public bool IsExpiredAt(DateTime utcNow) =>
        Status == ReservationStatus.Active && EnsureUtc(utcNow) >= ExpiresAt;

    public void Fulfill(DateTime utcNow)
    {
        EnsureActive("fulfill");
        var normalizedNow = EnsureUtc(utcNow);
        Status = ReservationStatus.Fulfilled;
        FulfilledAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new ReservationFulfilledDomainEvent(Id, OrderId, normalizedNow));
    }

    public void Release(string reason, DateTime utcNow)
    {
        EnsureActive("release");
        var normalizedReason = ValidateReason(reason);
        var normalizedNow = EnsureUtc(utcNow);
        Status = ReservationStatus.Released;
        ReleasedAt = normalizedNow;
        ReleaseReason = normalizedReason;
        Touch(normalizedNow);

        RaiseDomainEvent(new ReservationReleasedDomainEvent(Id, OrderId, normalizedReason, normalizedNow));
    }

    public void Expire(DateTime utcNow)
    {
        EnsureActive("expire");
        var normalizedNow = EnsureUtc(utcNow);
        if (normalizedNow < ExpiresAt)
            throw new InvalidOperationException("Cannot expire a reservation before its expiration timestamp.");

        Status = ReservationStatus.Expired;
        ExpiredAt = normalizedNow;
        ReleaseReason = "Reservation expired.";
        Touch(normalizedNow);

        RaiseDomainEvent(new ReservationExpiredDomainEvent(Id, OrderId, normalizedNow));
    }

    private void EnsureActive(string operation)
    {
        if (Status == ReservationStatus.Active) return;

        throw Status switch
        {
            ReservationStatus.Released => new InvalidOperationException($"Cannot {operation} a reservation that has already been released."),
            ReservationStatus.Fulfilled => new InvalidOperationException($"Cannot {operation} a reservation that has already been fulfilled."),
            ReservationStatus.Expired => new InvalidOperationException($"Cannot {operation} a reservation that has already expired."),
            _ => new InvalidOperationException($"Cannot {operation} a reservation in status '{Status}'.")
        };
    }
}
