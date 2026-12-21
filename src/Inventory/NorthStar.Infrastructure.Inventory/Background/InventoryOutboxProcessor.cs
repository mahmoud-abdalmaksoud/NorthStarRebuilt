using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Inventory.Outbox;

namespace NorthStar.Infrastructure.Inventory.Background;

/// <summary>
/// Reads unprocessed rows from inventory.OutboxMessages and publishes them as MediatR integration notifications.
/// </summary>
public sealed class InventoryOutboxProcessor(
    IServiceScopeFactory scopeFactory,
    InventoryOptions options,
    TimeProvider timeProvider,
    ILogger<InventoryOutboxProcessor> logger)
{
    public async Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();

        var useSqlLocking = dbContext.Database.IsSqlServer();
        await using var transaction = useSqlLocking
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var pending = useSqlLocking
            ? await dbContext.OutboxMessages
                .FromSql($"""
                    SELECT TOP ({batchSize}) *
                    FROM [inventory].[OutboxMessages] WITH (UPDLOCK, READPAST, ROWLOCK)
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
                var notification = InventoryOutboxMapper.Deserialize(message);
                if (notification is null)
                {
                    message.MarkFailed($"Unsupported outbox event type '{message.EventType}'.");
                    logger.LogWarning("Unsupported inventory outbox message {MessageId} of type {EventType}.",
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
                        "Inventory outbox message {MessageId} ({EventType}) exhausted retries ({Attempt}/{MaxAttempts}) and is dead-lettered.",
                        message.Id, message.EventType, message.RetryCount, options.OutboxMaxRetryAttempts);
                }
                else
                {
                    logger.LogWarning(exception,
                        "Failed to publish inventory outbox message {MessageId} ({EventType}) on attempt {Attempt}/{MaxAttempts}.",
                        message.Id, message.EventType, message.RetryCount, options.OutboxMaxRetryAttempts);
                }
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        return publishedCount;
    }
}
