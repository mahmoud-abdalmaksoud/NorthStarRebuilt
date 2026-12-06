using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Orders;
using NorthStar.Persistence.Orders;

namespace NorthStar.Infrastructure.Orders.Background;

/// <summary>
/// Periodically deletes expired checkout idempotency records so serialized order payloads
/// (containing customer shipping/billing PII) are not retained beyond Orders:IdempotencyRetentionHours.
/// </summary>
internal sealed class CheckoutIdempotencyCleanupService(
    IServiceScopeFactory scopeFactory,
    OrdersOptions options,
    TimeProvider timeProvider,
    ILogger<CheckoutIdempotencyCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.EnableBackgroundWorkers)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PurgeExpiredRecordsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Checkout idempotency retention cleanup cycle failed.");
            }
        }
    }

    internal async Task<int> PurgeExpiredRecordsAsync(CancellationToken cancellationToken)
    {
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();

        var deleted = await dbContext.CheckoutIdempotencyRecords
            .Where(record => record.ExpiresAt < nowUtc)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted > 0)
        {
            logger.LogInformation("Purged {DeletedRecordCount} expired checkout idempotency records older than {CutoffUtc:O}.",
                deleted, nowUtc);
        }

        return deleted;
    }
}
