using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NorthStar.Application.Orders.Abstractions;

namespace NorthStar.Persistence.Orders.Application;

internal sealed class OrdersUnitOfWork(OrdersDbContext context) : IOrdersUnitOfWork, IAsyncDisposable, IDisposable
{
    private IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("An orders transaction is already in progress.");
        if (context.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Start an orders transaction with a clean change tracker.");

        context.ChangeTracker.Clear();
        _transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No orders transaction is in progress.");
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new OrdersConcurrencyConflictException("The order record was modified concurrently.", exception);
        }
        catch (Exception exception) when (FindSqlException(exception) is { Number: 1205 } deadlock)
        {
            throw new OrdersConcurrencyConflictException("A database deadlock occurred while updating order data.", deadlock);
        }
        catch (DbUpdateException exception) when (FindSqlException(exception) is { Number: 2601 or 2627 } unique)
        {
            throw new OrdersUniqueConstraintException(
                ClassifyUniqueConstraint(unique.Message),
                "A unique constraint violation occurred while saving order data.",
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

    internal static SqlException? FindSqlException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql) return sql;
        }

        return null;
    }

    private static OrdersUniqueConstraintKind ClassifyUniqueConstraint(string message)
    {
        if (message.Contains("UX_Orders_OrderNumber", StringComparison.OrdinalIgnoreCase))
            return OrdersUniqueConstraintKind.OrderNumber;
        if (message.Contains("UX_CheckoutIdempotency_Customer_Key", StringComparison.OrdinalIgnoreCase))
            return OrdersUniqueConstraintKind.IdempotencyKey;
        if (message.Contains("PK_ProcessedPaymentEvents", StringComparison.OrdinalIgnoreCase))
            return OrdersUniqueConstraintKind.ProcessedPaymentEvent;
        return OrdersUniqueConstraintKind.Unknown;
    }
}
