using Microsoft.Extensions.Options;
using NorthStarRebuilt.Logging.Configuration;

namespace NorthStarRebuilt.Logging.Retention;

public sealed class LogRetentionBackgroundService(
    LogRetentionCleaner cleaner,
    IOptions<LogRetentionOptions> options,
    ILogger<LogRetentionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("Log retention background service is disabled by configuration.");
            return;
        }

        var interval = TimeSpan.FromMinutes(settings.CleanupIntervalMinutes);
        logger.LogInformation(
            "Log retention background service started (RetentionDays={RetentionDays}, IntervalMinutes={IntervalMinutes}, BatchSize={BatchSize}).",
            settings.RetentionDays,
            settings.CleanupIntervalMinutes,
            settings.BatchSize);

        using var timer = new PeriodicTimer(interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;

                await cleaner.PurgeExpiredLogsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Log retention cleanup cycle failed; will retry on the next scheduled interval.");
            }
        }
    }
}
