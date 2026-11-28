using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.Events;
using NorthStar.Domain.Inventory.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Inventory.Tests;

public sealed class StockReservationTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 14, 0, 0, DateTimeKind.Utc);
    private static readonly StockActor Actor = StockActor.From("order-service");

    [Fact]
    public void Create_SupportsMultipleLinesAndRejectsDuplicateInventoryItems()
    {
        var line1 = new StockReservationAllocation(InventoryItemId.New(), Guid.NewGuid(), null, WarehouseId.New(), 2);
        var line2 = new StockReservationAllocation(InventoryItemId.New(), Guid.NewGuid(), Guid.NewGuid(), WarehouseId.New(), 3);

        var reservation = StockReservation.Create(StockReservationId.New(), Guid.NewGuid(),
            [line1, line2], Actor, Now, Now.AddMinutes(15));

        Assert.Equal(ReservationStatus.Active, reservation.Status);
        Assert.Equal(2, reservation.Items.Count);
        Assert.Single(reservation.DomainEvents.OfType<StockReservedDomainEvent>());

        var duplicateLine = line1 with { Quantity = 1 };
        Assert.Throws<InvalidOperationException>(() => StockReservation.Create(
            StockReservationId.New(), Guid.NewGuid(), [line1, duplicateLine], Actor, Now, Now.AddMinutes(15)));

        Assert.Throws<ArgumentOutOfRangeException>(() => StockReservation.Create(
            StockReservationId.New(), Guid.NewGuid(), [line1], Actor, Now, Now));
    }

    [Fact]
    public void Fulfill_TransitionsToTerminalStateAndBlocksFurtherTransitions()
    {
        var reservation = CreateSampleReservation();

        // Fulfilling while still Active succeeds even if wall-clock passed ExpiresAt before expiration job ran.
        reservation.Fulfill(Now.AddMinutes(20));
        Assert.Equal(ReservationStatus.Fulfilled, reservation.Status);
        Assert.Equal(Now.AddMinutes(20), reservation.FulfilledAt);
        Assert.Single(reservation.DomainEvents.OfType<ReservationFulfilledDomainEvent>());

        Assert.Throws<InvalidOperationException>(() => reservation.Fulfill(Now.AddMinutes(21)));
        Assert.Throws<InvalidOperationException>(() => reservation.Release("Cancel", Now.AddMinutes(21)));
        Assert.Throws<InvalidOperationException>(() => reservation.Expire(Now.AddMinutes(21)));
    }

    [Fact]
    public void Release_TransitionsToTerminalStateAndBlocksFurtherTransitions()
    {
        var reservation = CreateSampleReservation();

        reservation.Release("Customer cancelled order", Now.AddMinutes(5));
        Assert.Equal(ReservationStatus.Released, reservation.Status);
        Assert.Equal(Now.AddMinutes(5), reservation.ReleasedAt);
        Assert.Equal("Customer cancelled order", reservation.ReleaseReason);
        Assert.Single(reservation.DomainEvents.OfType<ReservationReleasedDomainEvent>());

        Assert.Throws<InvalidOperationException>(() => reservation.Release("Again", Now.AddMinutes(6)));
        Assert.Throws<InvalidOperationException>(() => reservation.Fulfill(Now.AddMinutes(6)));
        Assert.Throws<InvalidOperationException>(() => reservation.Expire(Now.AddMinutes(20)));
    }

    [Fact]
    public void Expire_OnlyAllowedAtOrAfterExpiresAtAndBlocksFulfillment()
    {
        var reservation = CreateSampleReservation();

        Assert.False(reservation.IsExpiredAt(Now.AddMinutes(14)));
        Assert.Throws<InvalidOperationException>(() => reservation.Expire(Now.AddMinutes(14)));

        Assert.True(reservation.IsExpiredAt(Now.AddMinutes(15)));
        reservation.Expire(Now.AddMinutes(15));
        Assert.Equal(ReservationStatus.Expired, reservation.Status);
        Assert.Equal(Now.AddMinutes(15), reservation.ExpiredAt);
        Assert.Single(reservation.DomainEvents.OfType<ReservationExpiredDomainEvent>());

        Assert.Throws<InvalidOperationException>(() => reservation.Fulfill(Now.AddMinutes(16)));
        Assert.Throws<InvalidOperationException>(() => reservation.Release("Cancel", Now.AddMinutes(16)));
        Assert.Throws<InvalidOperationException>(() => reservation.Expire(Now.AddMinutes(16)));
    }

    private static StockReservation CreateSampleReservation() =>
        StockReservation.Create(
            StockReservationId.New(),
            Guid.NewGuid(),
            [new StockReservationAllocation(InventoryItemId.New(), Guid.NewGuid(), Guid.NewGuid(), WarehouseId.New(), 2)],
            Actor,
            Now,
            Now.AddMinutes(15));
}
