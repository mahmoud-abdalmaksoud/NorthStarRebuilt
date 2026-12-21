using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory;
using NorthStar.Application.Inventory.Commands;

namespace NorthStar.Infrastructure.Inventory.Background;

/// <summary>
/// Periodically expires active stock reservations past their TTL, restoring stock to available inventory.
/// </summary>
internal sealed class ReservationExpirationBackgroundService(
    IServiceScopeFactory scopeFactory,
    InventoryOptions options,
    ILogger<ReservationExpirationBackgroundService> logger) : BackgroundService
{
    private const int DefaultBatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.EnableBackgroundWorkers)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.ExpirationSweepIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                var result = await sender.Send(new ExpireReservationsCommand(DefaultBatchSize), stoppingToken);

                if (result.IsSuccess && result.Value.ExpiredCount > 0)
                {
                    logger.LogInformation("Expired {ExpiredCount} overdue inventory reservations.", result.Value.ExpiredCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Inventory reservation expiration sweep failed; will retry on next interval.");
            }
        }
    }
}
