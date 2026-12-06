using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Infrastructure.Auth.Tokens;

internal sealed class RefreshTokenService(
    AuthDbContext database,
    TimeProvider timeProvider,
    IOptions<RefreshTokenOptions> options,
    ILogger<RefreshTokenService>? logger = null)
    : IRefreshTokenService
{
    private readonly TimeSpan _lifetime = TimeSpan.FromDays(options.Value.LifetimeDays);
    private readonly ILogger<RefreshTokenService> _logger = logger ?? NullLogger<RefreshTokenService>.Instance;

    public async Task<IssuedRefreshToken?> IssueAsync(string userId, string? securityStamp, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(securityStamp) ||
            !string.Equals(await ReadSecurityStampAsync(userId, cancellationToken), securityStamp, StringComparison.Ordinal))
            return null;

        var now = timeProvider.GetUtcNow();
        var family = new RefreshTokenFamily
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SecurityStampHash = RefreshTokenSecret.Hash(securityStamp),
            ExpiresAt = now.Add(_lifetime)
        };
        database.RefreshTokenFamilies.Add(family);
        try
        {
            return await SaveTokenAsync(family, now, cancellationToken);
        }
        finally
        {
            database.Entry(family).State = EntityState.Detached;
        }
    }

    public async Task<RotatedRefreshToken?> RotateAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        var hash = RefreshTokenSecret.HashPresentedToken(refreshToken);
        if (hash is null) return null;
        var familyId = await FindFamilyIdAsync(hash, cancellationToken);
        if (familyId is null) return null;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var family = await LockFamilyAsync(familyId.Value, cancellationToken);
        if (family is null || family.RevokedAt is not null) return null;

        var now = timeProvider.GetUtcNow();
        if (family.ExpiresAt <= now) return null;

        var token = await database.RefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(entity => entity.Hash.SequenceEqual(hash), cancellationToken);
        if (token is null) return null;

        var wasAlreadyRotated = token.RotatedAt is not null;
        var (securityStamp, revocationReason) = wasAlreadyRotated
            ? (null, "TokenReuseDetected")
            : await ValidateActiveUserForRotationAsync(family, now, cancellationToken);
        if (securityStamp is null)
        {
            await RevokeFamilyAsync(family.Id, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _logger.LogWarning(
                "Refresh token family revoked during rotation. FamilyId={FamilyId}, SubjectId={SubjectId}, Reason={Reason}",
                family.Id,
                family.UserId,
                revocationReason);
            return null;
        }

        await database.RefreshTokens.Where(entity => entity.Hash.SequenceEqual(hash))
            .ExecuteUpdateAsync(setters => setters.SetProperty(entity => entity.RotatedAt, now), cancellationToken);
        var replacement = await SaveTokenAsync(family, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RotatedRefreshToken(family.UserId, securityStamp, replacement);
    }

    public async Task RevokeAsync(string userId, string? refreshToken, CancellationToken cancellationToken)
    {
        var hash = RefreshTokenSecret.HashPresentedToken(refreshToken);
        if (hash is null) return;
        var familyId = await FindFamilyIdAsync(hash, cancellationToken);
        if (familyId is null) return;

        // The update locks the same family row as rotation and checks ownership in SQL.
        await database.RefreshTokenFamilies
            .Where(family => family.Id == familyId.Value && family.UserId == userId && family.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entity => entity.RevokedAt, timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task RevokeAllForUserAsync(string userId, CancellationToken cancellationToken) =>
        database.RefreshTokenFamilies
            .Where(family => family.UserId == userId && family.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entity => entity.RevokedAt, timeProvider.GetUtcNow()), cancellationToken);

    private Task<Guid?> FindFamilyIdAsync(byte[] hash, CancellationToken cancellationToken) =>
        database.RefreshTokens.Where(token => token.Hash.SequenceEqual(hash))
            .Select(token => (Guid?)token.FamilyId).SingleOrDefaultAsync(cancellationToken);

    private Task<RefreshTokenFamily?> LockFamilyAsync(Guid familyId, CancellationToken cancellationToken) =>
        // All rotations acquire the family lock before re-reading token state. This includes requests on other hosts.
        database.RefreshTokenFamilies.FromSql($"""
            SELECT [Id], [UserId], [SecurityStampHash], [ExpiresAt], [RevokedAt]
            FROM [auth].[RefreshTokenFamilies] WITH (UPDLOCK, HOLDLOCK)
            WHERE [Id] = {familyId}
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    private Task<string?> ReadSecurityStampAsync(string userId, CancellationToken cancellationToken) =>
        database.Users.Where(user => user.Id == userId).Select(user => user.SecurityStamp).SingleOrDefaultAsync(cancellationToken);

    private async Task<(string? SecurityStamp, string Reason)> ValidateActiveUserForRotationAsync(
        RefreshTokenFamily family, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var userState = await database.Users
            .Where(user => user.Id == family.UserId)
            .Select(user => new { user.SecurityStamp, user.LockoutEnabled, user.LockoutEnd, user.TwoFactorEnabled })
            .SingleOrDefaultAsync(cancellationToken);

        if (userState is null)
            return (null, "UserNotFound");

        if (userState.TwoFactorEnabled || (userState.LockoutEnabled && userState.LockoutEnd.HasValue && userState.LockoutEnd.Value > now))
            return (null, "AccountLockedOut");

        return !string.IsNullOrEmpty(userState.SecurityStamp) &&
               CryptographicOperations.FixedTimeEquals(family.SecurityStampHash, RefreshTokenSecret.Hash(userState.SecurityStamp))
            ? (userState.SecurityStamp, string.Empty)
            : (null, "SecurityStampMismatch");
    }

    private Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken) =>
        database.RefreshTokenFamilies.Where(family => family.Id == familyId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entity => entity.RevokedAt, now), cancellationToken);

    private async Task<IssuedRefreshToken> SaveTokenAsync(RefreshTokenFamily family, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var token = RefreshTokenSecret.Generate();
        var entry = database.RefreshTokens.Add(new RefreshToken { Hash = RefreshTokenSecret.Hash(token), FamilyId = family.Id, CreatedAt = now });
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            // A failed operation can be retried in this scope without saving the abandoned token.
            entry.State = EntityState.Detached;
        }
        return new IssuedRefreshToken(token, family.ExpiresAt);
    }
}
