using NorthStar.Application.Orders.Abstractions;

namespace NorthStar.Application.Orders.Commands;

/// <summary>
/// Manages atomic Orders database transactions, bounded optimistic concurrency retries,
/// and mapping of SQL unique constraint violations into explicit Orders business errors.
/// </summary>
public sealed class OrdersCommandExecutor(IOrdersUnitOfWork unitOfWork, OrdersOptions options)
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
            catch (OrdersConcurrencyConflictException)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                if (attempt == maxAttempts)
                    return Result<T>.Failure(OrdersErrors.ConcurrentModification);
            }
            catch (OrdersUniqueConstraintException exception)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Result<T>.Failure(MapUniqueConstraintError(exception.Kind));
            }
            catch
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        return Result<T>.Failure(OrdersErrors.ConcurrentModification);
    }

    private static Error MapUniqueConstraintError(OrdersUniqueConstraintKind kind) => kind switch
    {
        OrdersUniqueConstraintKind.OrderNumber => OrdersErrors.DuplicateOrderNumber,
        OrdersUniqueConstraintKind.IdempotencyKey => OrdersErrors.CheckoutInProgress,
        OrdersUniqueConstraintKind.ProcessedPaymentEvent => OrdersErrors.DuplicatePaymentEvent,
        _ => OrdersErrors.ConcurrentModification
    };
}
