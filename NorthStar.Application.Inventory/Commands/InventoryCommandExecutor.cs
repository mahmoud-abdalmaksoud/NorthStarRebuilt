using NorthStar.Application.Inventory.Abstractions;

namespace NorthStar.Application.Inventory.Commands;

/// <summary>
/// Manages atomic database transactions, bounded optimistic concurrency retries, and mapping of
/// database unique-constraint violations into explicit Inventory business errors.
/// </summary>
public sealed class InventoryCommandExecutor(IInventoryUnitOfWork unitOfWork, InventoryOptions options)
{
    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken,
        bool retryOnConcurrency = true)
    {
        var maxAttempts = retryOnConcurrency ? options.MaxConcurrencyRetries : 1;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await unitOfWork.BeginAsync(cancellationToken);
            try
            {
                var result = await operation(cancellationToken);
                if (!result.IsSuccess)
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    return result;
                }

                await unitOfWork.CommitAsync(cancellationToken);
                return result;
            }
            catch (InventoryConcurrencyConflictException)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                if (attempt == maxAttempts)
                    return Result<T>.Failure(InventoryErrors.ConcurrentModification);
            }
            catch (InventoryUniqueConstraintException exception)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);

                // First-time concurrent inserts for the same (Product, Variant, Warehouse) key can safely retry and update.
                if (exception.Kind == InventoryUniqueConstraintKind.InventoryItemKey && attempt < maxAttempts)
                    continue;

                return Result<T>.Failure(MapUniqueConstraintError(exception.Kind));
            }
            catch
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        return Result<T>.Failure(InventoryErrors.ConcurrentModification);
    }

    private static Error MapUniqueConstraintError(InventoryUniqueConstraintKind kind) => kind switch
    {
        InventoryUniqueConstraintKind.WarehouseCode => InventoryErrors.WarehouseCodeConflict,
        InventoryUniqueConstraintKind.OrderReservation => InventoryErrors.DuplicateReservation,
        _ => InventoryErrors.ConcurrentModification
    };
}
