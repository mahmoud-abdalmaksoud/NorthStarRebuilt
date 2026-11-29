using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Orders;

namespace NorthStar.Infrastructure.Orders.Background;

/// <summary>
/// Periodically dispatches staged integration events from orders.OutboxMessages.
/// </summary>
internal sealed class OrdersOutboxBackgroundService(
    OrdersOutboxProcessor processor,
    OrdersOptions options,
    ILogger<OrdersOutboxBackgroundService> logger) : BackgroundService
{
    private const int DefaultBatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.EnableBackgroundWorkers)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.OutboxPollIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var published = await processor.ProcessBatchAsync(DefaultBatchSize, stoppingToken);
                if (published > 0)
                    logger.LogDebug("Published {PublishedCount} orders integration events from outbox.", published);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Orders outbox dispatch cycle failed; will retry on next interval.");
            }
        }
    }
}
