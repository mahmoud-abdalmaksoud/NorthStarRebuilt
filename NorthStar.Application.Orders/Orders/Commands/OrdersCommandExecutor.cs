using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Orders.Abstractions;

namespace NorthStar.Application.Orders.Commands;

/// <summary>
/// Manages atomic Orders database transactions, bounded optimistic concurrency retries,
/// and mapping of SQL unique constraint violations into explicit Orders business errors.
/// </summary>
public sealed class OrdersCommandExecutor(
    IOrdersUnitOfWork unitOfWork,
    OrdersOptions options,
    ILogger<OrdersCommandExecutor>? logger = null)
{
    private readonly ILogger<OrdersCommandExecutor> _logger = logger ?? NullLogger<OrdersCommandExecutor>.Instance;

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
                {
                    _logger.LogWarning("Orders command exhausted optimistic concurrency retries. ResultType={ResultType}, Attempts={Attempts}",
                        typeof(T).Name, maxAttempts);
                    return Result<T>.Failure(OrdersErrors.ConcurrentModification);
                }

                _logger.LogDebug("Orders command encountered concurrency conflict; retrying. ResultType={ResultType}, Attempt={Attempt}, MaxAttempts={MaxAttempts}",
                    typeof(T).Name, attempt, maxAttempts);
            }
            catch (OrdersUniqueConstraintException exception)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                _logger.LogWarning("Orders command hit unique constraint violation. ConstraintKind={ConstraintKind}, ResultType={ResultType}",
                    exception.Kind, typeof(T).Name);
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
