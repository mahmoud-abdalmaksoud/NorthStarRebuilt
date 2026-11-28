using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NorthStar.Application.Inventory.Abstractions;

namespace NorthStar.Persistence.Inventory.Application;

internal sealed class InventoryUnitOfWork(InventoryDbContext context) : IInventoryUnitOfWork, IAsyncDisposable, IDisposable
{
    private IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("An inventory transaction is already in progress.");
        if (context.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Start an inventory transaction with a clean change tracker.");

        context.ChangeTracker.Clear();
        _transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No inventory transaction is in progress.");
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new InventoryConcurrencyConflictException(
                "The inventory record was modified concurrently.", exception);
        }
        catch (Exception exception) when (FindSqlException(exception) is { Number: 1205 } deadlock)
        {
            throw new InventoryConcurrencyConflictException(
                "A database deadlock occurred while updating inventory.", deadlock);
        }
        catch (DbUpdateException exception) when (FindSqlException(exception) is { Number: 2601 or 2627 } unique)
        {
            throw new InventoryUniqueConstraintException(
                ClassifyUniqueConstraint(unique.Message),
                "A unique constraint violation occurred while saving inventory data.",
                exception);
        }

        _transaction = null;
        await transaction.DisposeAsync();
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction;
        _transaction = null;
        try
        {
            if (transaction?.GetDbTransaction().Connection is not null)
                await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            finally
            {
                context.ChangeTracker.Clear();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
            await RollbackAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        var transaction = _transaction;
        _transaction = null;
        if (transaction is null) return;
        try { transaction.Dispose(); }
        finally { context.ChangeTracker.Clear(); }
    }

    private static SqlException? FindSqlException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql) return sql;
        }

        return null;
    }

    private static InventoryUniqueConstraintKind ClassifyUniqueConstraint(string message)
    {
        if (message.Contains("UX_Warehouses_Code", StringComparison.OrdinalIgnoreCase))
            return InventoryUniqueConstraintKind.WarehouseCode;
        if (message.Contains("UX_InventoryItems_", StringComparison.OrdinalIgnoreCase))
            return InventoryUniqueConstraintKind.InventoryItemKey;
        if (message.Contains("UX_StockReservations_OrderId_ActiveOrFulfilled", StringComparison.OrdinalIgnoreCase))
            return InventoryUniqueConstraintKind.OrderReservation;
        return InventoryUniqueConstraintKind.Unknown;
    }
}
