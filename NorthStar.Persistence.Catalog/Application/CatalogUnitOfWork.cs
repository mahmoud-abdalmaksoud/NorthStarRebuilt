using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Persistence.Catalog.Application;

internal sealed class CatalogUnitOfWork(CatalogDbContext context) : ICatalogUnitOfWork, IAsyncDisposable, IDisposable
{
    private IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null) throw new InvalidOperationException("A catalog command is already in progress.");
        if (context.ChangeTracker.HasChanges()) throw new InvalidOperationException("Start a catalog command with a clean unit of work.");
        context.ChangeTracker.Clear();
        _transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No catalog command is in progress.");
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new CatalogWriteConflictException("catalog.concurrency", "The product changed. Reload it before submitting another command.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new CatalogWriteConflictException("catalog.sku_conflict", "A product or variant SKU is already reserved.", exception);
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
                if (transaction is not null) await transaction.DisposeAsync();
            }
            finally { context.ChangeTracker.Clear(); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null) await RollbackAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        var transaction = _transaction;
        _transaction = null;
        if (transaction is null) return;
        try { transaction.Dispose(); }
        finally { context.ChangeTracker.Clear(); }
    }
}
