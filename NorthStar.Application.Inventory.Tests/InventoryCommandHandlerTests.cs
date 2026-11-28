using NorthStar.Application.Common;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Domain.Inventory.Enums;
using Xunit;

namespace NorthStar.Application.Inventory.Tests;

public sealed class InventoryCommandHandlerTests
{
    [Fact]
    public async Task WarehouseCommands_CreateUpdateToggleAndRejectDuplicateCode()
    {
        await using var harness = new InMemoryInventoryHarness();

        var created = await harness.Sender.Send(new CreateWarehouseCommand("wh-cairo", "Cairo Main", "10 Tahrir Sq", "Cairo", "Egypt"));
        Assert.True(created.IsSuccess);
        Assert.Equal("WH-CAIRO", created.Value.Code);
        Assert.True(created.Value.IsActive);

        var duplicate = await harness.Sender.Send(new CreateWarehouseCommand("WH-CAIRO", "Other", "20 St", "Giza", "Egypt"));
        Assert.False(duplicate.IsSuccess);
        Assert.Equal("inventory.warehouse_code_conflict", duplicate.Errors[0].Code);

        var deactivated = await harness.Sender.Send(new SetWarehouseActiveCommand(created.Value.Id, false));
        Assert.True(deactivated.IsSuccess);
        Assert.False(deactivated.Value.IsActive);

        var updated = await harness.Sender.Send(new UpdateWarehouseCommand(created.Value.Id, "wh-giza", "Giza Hub", "25 St", "Giza", "Egypt"));
        Assert.True(updated.IsSuccess);
        Assert.Equal("WH-GIZA", updated.Value.Code);
    }

    [Fact]
    public async Task ReceiveAndTransferStock_ValidatesCatalogWarehouseAndCreatesLinkedMovements()
    {
        await using var harness = new InMemoryInventoryHarness();
        var (productId, variantId) = harness.Catalog.AddVariantProduct();

        var whA = (await harness.Sender.Send(new CreateWarehouseCommand("WH-A", "Hub A", "Addr A", "Cairo", "Egypt"))).Value.Id;
        var whB = (await harness.Sender.Send(new CreateWarehouseCommand("WH-B", "Hub B", "Addr B", "Alex", "Egypt"))).Value.Id;

        // Missing variant ID for variant-based product fails validation check.
        var missingVariant = await harness.Sender.Send(new ReceiveStockCommand(productId, null, whA, 10, "PO-1", "admin-1"));
        Assert.False(missingVariant.IsSuccess);
        Assert.Equal("inventory.variant_required", missingVariant.Errors[0].Code);

        // Valid receipt creates InventoryItem and StockIn movement.
        var receipt = await harness.Sender.Send(new ReceiveStockCommand(productId, variantId, whA, 20, "PO-1", "admin-1", LowStockThreshold: 5));
        Assert.True(receipt.IsSuccess);
        Assert.Equal(20, receipt.Value.OnHandQuantity);
        Assert.Equal(20, receipt.Value.AvailableQuantity);

        // Deactivate destination warehouse -> transfer rejected.
        await harness.Sender.Send(new SetWarehouseActiveCommand(whB, false));
        var blockedTransfer = await harness.Sender.Send(new TransferStockCommand(productId, variantId, whA, whB, 5, "Move", "admin-1"));
        Assert.False(blockedTransfer.IsSuccess);
        Assert.Equal("inventory.warehouse_inactive", blockedTransfer.Errors[0].Code);

        // Reactivate destination -> transfer succeeds atomically with shared TransferId.
        await harness.Sender.Send(new SetWarehouseActiveCommand(whB, true));
        var transfer = await harness.Sender.Send(new TransferStockCommand(productId, variantId, whA, whB, 8, "Rebalance", "admin-1"));
        Assert.True(transfer.IsSuccess);
        Assert.Equal(12, transfer.Value.SourceAvailableAfter);
        Assert.Equal(8, transfer.Value.DestinationAvailableAfter);
        Assert.Equal(3, harness.Store.Movements.Count);
        Assert.Contains(harness.Store.Movements, m => m.MovementType == StockMovementType.TransferOut && m.ReferenceId == transfer.Value.TransferId);
        Assert.Contains(harness.Store.Movements, m => m.MovementType == StockMovementType.TransferIn && m.ReferenceId == transfer.Value.TransferId);
    }

    [Fact]
    public async Task ReservationWorkflow_SupportsAutoAllocationFulfillReleaseExpireAndAntiDuplication()
    {
        await using var harness = new InMemoryInventoryHarness();
        var standaloneId = harness.Catalog.AddStandaloneProduct();
        var (productId, variantId) = harness.Catalog.AddVariantProduct();

        var whSmall = (await harness.Sender.Send(new CreateWarehouseCommand("WH-SMALL", "Small", "Addr 1", "Cairo", "Egypt"))).Value.Id;
        var whBig = (await harness.Sender.Send(new CreateWarehouseCommand("WH-BIG", "Big", "Addr 2", "Alex", "Egypt"))).Value.Id;

        await harness.Sender.Send(new ReceiveStockCommand(standaloneId, null, whSmall, 2, "Seed", "admin-1"));
        await harness.Sender.Send(new ReceiveStockCommand(standaloneId, null, whBig, 10, "Seed", "admin-1"));
        await harness.Sender.Send(new ReceiveStockCommand(productId, variantId, whBig, 5, "Seed", "admin-1"));

        var orderId = Guid.NewGuid();
        var reserveResult = await harness.ReservationService.ReserveForOrderAsync(new ReserveOrderStockRequest(
            orderId,
            [
                new ReserveOrderStockItemRequest(standaloneId, null, 4), // Auto-allocates to whBig (10 available)
                new ReserveOrderStockItemRequest(productId, variantId, 3, whBig)
            ],
            "order-svc"), CancellationToken.None);

        Assert.True(reserveResult.IsSuccess);
        Assert.Equal(ReservationStatus.Active, reserveResult.Value.Status);
        Assert.Equal(2, reserveResult.Value.Items.Count);
        Assert.All(reserveResult.Value.Items, item => Assert.Equal(whBig, item.WarehouseId));

        // Duplicate order reservation is rejected.
        var duplicate = await harness.ReservationService.ReserveForOrderAsync(new ReserveOrderStockRequest(
            orderId, [new ReserveOrderStockItemRequest(standaloneId, null, 1)], "order-svc"), CancellationToken.None);
        Assert.False(duplicate.IsSuccess);
        Assert.Equal("inventory.duplicate_reservation", duplicate.Errors[0].Code);

        // Adjusting stock below reserved quantity fails cleanly.
        var badAdjust = await harness.Sender.Send(new AdjustStockCommand(productId, variantId, whBig, -3, "Shrinkage", "admin-1"));
        Assert.False(badAdjust.IsSuccess);
        Assert.Equal("inventory.invalid_stock_adjustment", badAdjust.Errors[0].Code);

        // Fulfill reduces OnHand and Reserved together while keeping Available unchanged.
        var fulfilled = await harness.ReservationService.FulfillReservationAsync(reserveResult.Value.Id, "order-svc", CancellationToken.None);
        Assert.True(fulfilled.IsSuccess);
        Assert.Equal(ReservationStatus.Fulfilled, fulfilled.Value.Status);

        var variantStock = harness.Store.Items.Single(i => i.ProductId == productId && i.WarehouseId.Value == whBig);
        Assert.Equal(2, variantStock.OnHandQuantity);
        Assert.Equal(0, variantStock.ReservedQuantity);
        Assert.Equal(2, variantStock.AvailableQuantity);

        // Double fulfillment fails cleanly.
        var doubleFulfill = await harness.ReservationService.FulfillReservationAsync(reserveResult.Value.Id, "order-svc", CancellationToken.None);
        Assert.False(doubleFulfill.IsSuccess);
        Assert.Equal("inventory.reservation_already_fulfilled", doubleFulfill.Errors[0].Code);

        // Reserve again for a new order and let it expire via ExpireReservationsCommand.
        var order2 = Guid.NewGuid();
        var res2 = await harness.ReservationService.ReserveForOrderAsync(new ReserveOrderStockRequest(
            order2, [new ReserveOrderStockItemRequest(productId, variantId, 2, whBig)], "order-svc", TimeSpan.FromMinutes(10)), CancellationToken.None);
        Assert.True(res2.IsSuccess);
        Assert.Equal(0, variantStock.AvailableQuantity);

        harness.Clock.Advance(TimeSpan.FromMinutes(11));
        var sweep = await harness.Sender.Send(new ExpireReservationsCommand(50));
        Assert.True(sweep.IsSuccess);
        Assert.Equal(1, sweep.Value.ExpiredCount);
        Assert.Equal(2, variantStock.AvailableQuantity);
        Assert.Equal(0, variantStock.ReservedQuantity);

        // Trying to fulfill an expired reservation fails with ReservationExpired.
        var lateFulfill = await harness.ReservationService.FulfillReservationAsync(res2.Value.Id, "order-svc", CancellationToken.None);
        Assert.False(lateFulfill.IsSuccess);
        Assert.Equal("inventory.reservation_expired", lateFulfill.Errors[0].Code);
    }

    [Fact]
    public async Task ConcurrencyRetry_RetriesTransientConflictAndReturnsErrorWhenExhausted()
    {
        await using var harness = new InMemoryInventoryHarness(new InventoryOptions { MaxConcurrencyRetries = 3 });
        var productId = harness.Catalog.AddStandaloneProduct();
        var whId = (await harness.Sender.Send(new CreateWarehouseCommand("WH-1", "Hub", "Addr", "Cairo", "Egypt"))).Value.Id;
        await harness.Sender.Send(new ReceiveStockCommand(productId, null, whId, 10, "Seed", "admin-1"));

        // Transient conflict on first 2 attempts -> succeeds on attempt 3!
        harness.Store.RemainingConcurrencyFailures = 2;
        var ok = await harness.Sender.Send(new DecreaseStockCommand(productId, null, whId, 1, StockMovementType.DamagedStock, "Broken", "admin-1"));
        Assert.True(ok.IsSuccess);

        // Persistent conflict across all 3 attempts -> returns ConcurrentModification.
        harness.Store.RemainingConcurrencyFailures = 5;
        var failed = await harness.Sender.Send(new DecreaseStockCommand(productId, null, whId, 1, StockMovementType.DamagedStock, "Broken", "admin-1"));
        Assert.False(failed.IsSuccess);
        Assert.Equal("inventory.concurrent_modification", failed.Errors[0].Code);

        // Unique order reservation violation maps directly without wasting retries.
        harness.Store.RemainingConcurrencyFailures = 0;
        harness.Store.NextUniqueFailure = InventoryUniqueConstraintKind.OrderReservation;
        var dupRace = await harness.Sender.Send(new ReserveStockCommand(
            Guid.NewGuid(), [new ReserveStockLineCommand(productId, null, 1, whId)], "order-svc"));
        Assert.False(dupRace.IsSuccess);
        Assert.Equal("inventory.duplicate_reservation", dupRace.Errors[0].Code);
    }

    [Fact]
    public async Task ValidationPipeline_RejectsInvalidRequestsBeforeHandler()
    {
        await using var harness = new InMemoryInventoryHarness();

        var invalidReceive = await harness.Sender.Send(new ReceiveStockCommand(Guid.Empty, null, Guid.Empty, 0, "", ""));
        Assert.False(invalidReceive.IsSuccess);
        Assert.All(invalidReceive.Errors, e => Assert.Equal(ErrorKind.Validation, e.Kind));
        Assert.Equal(0, harness.Store.CommitCount);
    }
}
