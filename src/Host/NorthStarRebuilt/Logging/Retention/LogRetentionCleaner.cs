using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Persistence;

namespace NorthStarRebuilt.Logging.Retention;

public sealed class LogRetentionCleaner(
    IServiceScopeFactory scopeFactory,
    IOptions<LogRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<LogRetentionCleaner> logger)
{
    private const string DeleteBatchSql = """
        DELETE TOP (@batchSize)
        FROM [dbo].[ApplicationLogs]
        WHERE [Timestamp] < @cutoffUtc;
        """;

    public async Task<int> PurgeExpiredLogsAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return 0;
        }

        var cutoffUtc = timeProvider.GetUtcNow().UtcDateTime.AddDays(-settings.RetentionDays);
        var totalDeleted = 0;

        for (var batch = 0; batch < settings.MaxBatchesPerRun; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<LoggingDbContext>();
            dbContext.Database.SetCommandTimeout(TimeSpan.FromSeconds(settings.CommandTimeoutSeconds));

            var batchSizeParam = new SqlParameter("@batchSize", settings.BatchSize);
            var cutoffParam = new SqlParameter("@cutoffUtc", cutoffUtc);

            var deleted = await dbContext.Database.ExecuteSqlRawAsync(
                DeleteBatchSql,
                [batchSizeParam, cutoffParam],
                cancellationToken);

            totalDeleted += deleted;

            if (deleted < settings.BatchSize)
            {
                break;
            }

            // Brief yield between batches to avoid lock contention with live traffic.
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }

        if (totalDeleted > 0)
        {
            logger.LogInformation(
                "Log retention cleanup purged {DeletedLogCount} expired log records older than {CutoffUtc:O} (RetentionDays={RetentionDays}).",
                totalDeleted,
                cutoffUtc,
                settings.RetentionDays);
        }
        else
        {
            logger.LogDebug(
                "Log retention cleanup found no expired log records older than {CutoffUtc:O}.",
                cutoffUtc);
        }

        return totalDeleted;
    }
}
