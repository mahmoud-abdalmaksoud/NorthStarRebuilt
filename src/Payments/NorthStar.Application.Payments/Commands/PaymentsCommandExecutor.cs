using NorthStar.Application.Payments.Abstractions;

namespace NorthStar.Application.Payments.Commands;

public sealed class PaymentsCommandExecutor(
    IPaymentsUnitOfWork unitOfWork,
    PaymentsOptions options)
{
    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken)
    {
        var maxRetries = Math.Max(1, options.MaxConcurrencyRetries);

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            await unitOfWork.BeginAsync(cancellationToken);
            try
            {
                var result = await operation(cancellationToken);
                if (!result.IsSuccess)
                {
                    await unitOfWork.RollbackAsync(cancellationToken);
                    return result;
                }

                await unitOfWork.CommitAsync(cancellationToken);
                return result;
            }
            catch (PaymentsConcurrencyConflictException)
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                if (attempt == maxRetries)
                    return Result<T>.Failure(PaymentsErrors.ConcurrentModification);
            }
            catch (PaymentsUniqueConstraintException unique)
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                return Result<T>.Failure(MapUniqueConstraintError(unique.Kind));
            }
            catch
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                throw;
            }
        }

        return Result<T>.Failure(PaymentsErrors.ConcurrentModification);
    }

    private static Error MapUniqueConstraintError(PaymentsUniqueConstraintKind kind) => kind switch
    {
        PaymentsUniqueConstraintKind.ProcessedWebhookEvent => PaymentsErrors.DuplicateWebhookEvent,
        PaymentsUniqueConstraintKind.ActiveOrderPayment => PaymentsErrors.ActivePaymentAlreadyExists,
        _ => PaymentsErrors.ConcurrentModification
    };
}
