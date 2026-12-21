using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NorthStar.Infrastructure.Auth.Tokens;

/// <summary>
/// Periodically purges expired and revoked refresh token families (cascading to rotated tokens)
/// to bound table growth and limit token history retention.
/// </summary>
internal sealed class RefreshTokenCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptions<RefreshTokenOptions> options,
    TimeProvider timeProvider,
    ILogger<RefreshTokenCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.EnableCleanupWorker)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Clamp(settings.CleanupIntervalMinutes, 5, 1440)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PurgeExpiredFamiliesAsync(settings, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Refresh token retention cleanup cycle failed.");
            }
        }
    }

    internal async Task<int> PurgeExpiredFamiliesAsync(RefreshTokenOptions settings, CancellationToken cancellationToken)
    {
        var retentionDays = Math.Clamp(settings.CleanupRetentionDays, 1, 90);
        var cutoff = timeProvider.GetUtcNow().AddDays(-retentionDays);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var deleted = await dbContext.RefreshTokenFamilies
            .Where(f => f.ExpiresAt < cutoff || (f.RevokedAt != null && f.RevokedAt < cutoff))
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted > 0)
        {
            logger.LogInformation("Purged {DeletedFamilyCount} expired/revoked refresh token families older than {CutoffUtc:O}.",
                deleted, cutoff);
        }

        return deleted;
    }
}
