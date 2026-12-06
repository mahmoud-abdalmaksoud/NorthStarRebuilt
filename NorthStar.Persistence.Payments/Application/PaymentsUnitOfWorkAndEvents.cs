using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Persistence.Payments.Entities;

namespace NorthStar.Persistence.Payments.Application;

internal sealed class ProcessedWebhookEventStore(PaymentsDbContext context) : IProcessedWebhookEventStore
{
    public Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken) =>
        context.ProcessedWebhookEvents.AsNoTracking()
            .AnyAsync(e => e.Provider == provider && e.ProviderEventId == providerEventId, cancellationToken);

    public void Stage(
        string provider,
        string providerEventId,
        string eventType,
        Guid? paymentId,
        Guid? orderId,
        string outcome,
        DateTime processedAtUtc) =>
        context.ProcessedWebhookEvents.Add(new ProcessedWebhookEvent(
            provider, providerEventId, eventType, paymentId, orderId, outcome, processedAtUtc));

    public async Task<bool> TryRecordAsync(
        string provider,
        string providerEventId,
        string eventType,
        Guid? paymentId,
        Guid? orderId,
        string outcome,
        DateTime processedAtUtc,
        CancellationToken cancellationToken)
    {
        context.ProcessedWebhookEvents.Add(new ProcessedWebhookEvent(
            provider, providerEventId, eventType, paymentId, orderId, outcome, processedAtUtc));

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            return true;
        }
        catch (DbUpdateException exception) when (PaymentsUnitOfWork.FindSqlException(exception) is { Number: 2601 or 2627 })
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }
}

internal sealed class PaymentsUnitOfWork(PaymentsDbContext context) : IPaymentsUnitOfWork, IAsyncDisposable, IDisposable
{
    private IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("A payments transaction is already in progress.");
        if (context.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Start a payments transaction with a clean change tracker.");

        context.ChangeTracker.Clear();
        _transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No payments transaction is in progress.");
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new PaymentsConcurrencyConflictException("The payment record was modified concurrently.", exception);
        }
        catch (Exception exception) when (FindSqlException(exception) is { Number: 1205 } deadlock)
        {
            throw new PaymentsConcurrencyConflictException("A database deadlock occurred while updating payment data.", deadlock);
        }
        catch (DbUpdateException exception) when (FindSqlException(exception) is { Number: 2601 or 2627 } unique)
        {
            throw new PaymentsUniqueConstraintException(
                ClassifyUniqueConstraint(unique.Message),
                "A unique constraint violation occurred while saving payment data.",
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

    private static PaymentsUniqueConstraintKind ClassifyUniqueConstraint(string message)
    {
        if (message.Contains("UX_Payments_ExternalSessionId", StringComparison.OrdinalIgnoreCase))
            return PaymentsUniqueConstraintKind.ExternalSessionId;
        if (message.Contains("UX_Payments_OrderId_Active", StringComparison.OrdinalIgnoreCase))
            return PaymentsUniqueConstraintKind.ActiveOrderPayment;
        if (message.Contains("PK_ProcessedWebhookEvents", StringComparison.OrdinalIgnoreCase))
            return PaymentsUniqueConstraintKind.ProcessedWebhookEvent;
        return PaymentsUniqueConstraintKind.Unknown;
    }
}
