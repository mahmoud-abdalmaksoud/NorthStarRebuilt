using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Persistence.Payments;
using NorthStar.Persistence.Payments.Outbox;

namespace NorthStar.Infrastructure.Payments.Background;

/// <summary>
/// Reads unprocessed rows from payments.OutboxMessages and publishes them as MediatR integration events.
/// Guarded by a SemaphoreSlim so immediate post-webhook flushes and background polling never double-dispatch concurrently.
/// </summary>
public sealed class PaymentsOutboxProcessor(
    IServiceScopeFactory scopeFactory,
    PaymentsOptions options,
    TimeProvider timeProvider,
    ILogger<PaymentsOutboxProcessor> logger) : IPaymentsOutboxTrigger, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public async Task FlushBestEffortAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ProcessBatchAsync(25, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Immediate best-effort payments outbox flush failed; background worker will retry.");
        }
    }

    public async Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();

            var useSqlLocking = dbContext.Database.IsSqlServer();
            await using var transaction = useSqlLocking
                ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var pending = useSqlLocking
                ? await dbContext.OutboxMessages
                    .FromSql($"""
                        SELECT TOP ({batchSize}) *
                        FROM [payments].[OutboxMessages] WITH (UPDLOCK, READPAST, ROWLOCK)
                        WHERE [ProcessedAt] IS NULL AND [RetryCount] < {options.OutboxMaxRetryAttempts}
                        ORDER BY [OccurredAt] ASC
                        """)
                    .ToListAsync(cancellationToken)
                : await dbContext.OutboxMessages
                    .Where(m => m.ProcessedAt == null && m.RetryCount < options.OutboxMaxRetryAttempts)
                    .OrderBy(m => m.OccurredAt)
                    .Take(batchSize)
                    .ToListAsync(cancellationToken);

            if (pending.Count == 0)
            {
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);
                return 0;
            }

            var publishedCount = 0;
            foreach (var message in pending)
            {
                try
                {
                    var notification = PaymentOutboxMapper.Deserialize(message);
                    if (notification is null)
                    {
                        message.MarkFailed($"Unsupported outbox event type '{message.EventType}'.");
                        logger.LogWarning("Unsupported payments outbox message {MessageId} of type {EventType}.",
                            message.Id, message.EventType);
                        continue;
                    }

                    await publisher.Publish(notification, cancellationToken);
                    message.MarkProcessed(timeProvider.GetUtcNow().UtcDateTime);
                    publishedCount++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    message.MarkFailed(exception.Message);
                    if (message.RetryCount >= options.OutboxMaxRetryAttempts)
                    {
                        logger.LogError(exception,
                            "Payments outbox message {MessageId} ({EventType}) exhausted retries ({Attempt}/{MaxAttempts}).",
                            message.Id, message.EventType, message.RetryCount, options.OutboxMaxRetryAttempts);
                    }
                    else
                    {
                        logger.LogWarning(exception,
                            "Failed to publish payments outbox message {MessageId} ({EventType}) on attempt {Attempt}/{MaxAttempts}.",
                            message.Id, message.EventType, message.RetryCount, options.OutboxMaxRetryAttempts);
                    }
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return publishedCount;
        }
        finally
        {
            _gate.Release();
        }
    }
}

internal sealed class PaymentsOutboxBackgroundService(
    PaymentsOutboxProcessor processor,
    PaymentsOptions options,
    ILogger<PaymentsOutboxBackgroundService> logger) : BackgroundService
{
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.EnableBackgroundWorkers)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.OutboxPollIntervalSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await processor.ProcessBatchAsync(BatchSize, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Payments outbox background worker cycle failed.");
            }
        }
    }
}
