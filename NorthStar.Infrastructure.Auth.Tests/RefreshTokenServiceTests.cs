using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class RefreshTokenServiceTests
{
    [SqlServerFact]
    public async Task Existing_identity_users_can_issue_hashed_tokens_with_an_absolute_lifetime()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        var clock = new TestClock();
        await using var provider = CreateProvider(fixture.ConnectionString, clock, lifetimeDays: 4);
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var initialMigration = database.Database.GetMigrations().Single(name => name.EndsWith("_InitialAuth", StringComparison.Ordinal));
        await database.GetService<IMigrator>().MigrateAsync(initialMigration);
        var user = await CreateUserAsync(scope.ServiceProvider, "customer");
        await database.Database.MigrateAsync();

        var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        var original = await IssueAsync(refreshTokens, user);
        var other = await IssueAsync(refreshTokens, user);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", original.Token);
        Assert.NotEqual(original.Token, other.Token);
        Assert.Equal(clock.UtcNow.AddDays(4), original.ExpiresAt);

        clock.UtcNow = clock.UtcNow.AddDays(1);
        EventHandler<SavingChangesEventArgs> rejectSave = (_, _) => throw new InvalidOperationException("Simulated token insert failure.");
        database.SavingChanges += rejectSave;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => refreshTokens.RotateAsync(original.Token, CancellationToken.None));
        }
        finally
        {
            database.SavingChanges -= rejectSave;
        }

        var rotated = await refreshTokens.RotateAsync(original.Token, CancellationToken.None);
        Assert.NotNull(rotated);
        Assert.Equal(user.Id, rotated.UserId);
        Assert.NotEqual(original.Token, rotated.RefreshToken.Token);
        Assert.Equal(original.ExpiresAt, rotated.RefreshToken.ExpiresAt);

        var hashes = await database.Database.SqlQueryRaw<byte[]>("SELECT [Hash] AS [Value] FROM [auth].[RefreshTokens]").ToListAsync();
        var expectedHashes = new[] { original.Token, other.Token, rotated.RefreshToken.Token }
            .Select(token => SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        Assert.Equal(3, hashes.Count);
        foreach (var expectedHash in expectedHashes)
            Assert.Contains(hashes, hash => hash.SequenceEqual(expectedHash));

        var unknown = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        Assert.Null(await refreshTokens.RotateAsync(unknown, CancellationToken.None));
        clock.UtcNow = original.ExpiresAt;
        Assert.Null(await refreshTokens.RotateAsync(rotated.RefreshToken.Token, CancellationToken.None));
    }

    [SqlServerFact]
    public async Task Concurrent_rotation_succeeds_once_and_replay_invalidates_only_that_family()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        await using var provider = CreateProvider(fixture.ConnectionString, new TestClock());
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await database.Database.MigrateAsync();
        var user = await CreateUserAsync(scope.ServiceProvider, "customer");
        var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        var original = await IssueAsync(refreshTokens, user);
        var otherSession = await IssueAsync(refreshTokens, user);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var attempt = provider.CreateAsyncScope();
            var tokens = attempt.ServiceProvider.GetRequiredService<IRefreshTokenService>();
            return await tokens.RotateAsync(original.Token, CancellationToken.None);
        }));

        var replacement = Assert.Single(attempts.OfType<RotatedRefreshToken>()).RefreshToken.Token;
        Assert.Null(await refreshTokens.RotateAsync(replacement, CancellationToken.None));
        Assert.Null(await refreshTokens.RotateAsync(original.Token, CancellationToken.None));
        Assert.NotNull(await refreshTokens.RotateAsync(otherSession.Token, CancellationToken.None));
        Assert.Equal(1, await database.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM [auth].[RefreshTokenFamilies] WHERE [RevokedAt] IS NOT NULL").SingleAsync());
    }

    [SqlServerFact]
    public async Task Logout_checks_ownership_and_a_changed_identity_stamp_invalidates_previous_sessions()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        var clock = new TestClock();
        await using var provider = CreateProvider(fixture.ConnectionString, clock);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var database = services.GetRequiredService<AuthDbContext>();
        await database.Database.MigrateAsync();
        var owner = await CreateUserAsync(services, "owner");
        var otherUser = await CreateUserAsync(services, "other-user");
        var refreshTokens = services.GetRequiredService<IRefreshTokenService>();
        var firstSession = await IssueAsync(refreshTokens, owner);
        var secondSession = await IssueAsync(refreshTokens, owner);
        Assert.Equal(clock.UtcNow.AddDays(30), firstSession.ExpiresAt);

        await refreshTokens.RevokeAsync(otherUser.Id, firstSession.Token, CancellationToken.None);
        var rotated = await refreshTokens.RotateAsync(firstSession.Token, CancellationToken.None);
        Assert.NotNull(rotated);
        await refreshTokens.RevokeAsync(owner.Id, rotated.RefreshToken.Token, CancellationToken.None);
        await refreshTokens.RevokeAsync(owner.Id, rotated.RefreshToken.Token, CancellationToken.None);
        Assert.Null(await refreshTokens.RotateAsync(rotated.RefreshToken.Token, CancellationToken.None));

        var previousStamp = owner.SecurityStamp!;
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True((await users.UpdateSecurityStampAsync(owner)).Succeeded);
        Assert.Null(await refreshTokens.RotateAsync(secondSession.Token, CancellationToken.None));
        Assert.Null(await refreshTokens.IssueAsync(owner.Id, previousStamp, CancellationToken.None));
        var newSession = await IssueAsync(refreshTokens, owner);
        Assert.NotNull(await refreshTokens.RotateAsync(newSession.Token, CancellationToken.None));

        Assert.True((await users.DeleteAsync(owner)).Succeeded);
        Assert.Empty(await database.Database.SqlQueryRaw<Guid>("SELECT [Id] AS [Value] FROM [auth].[RefreshTokenFamilies]").ToListAsync());
        Assert.Empty(await database.Database.SqlQueryRaw<byte[]>("SELECT [Hash] AS [Value] FROM [auth].[RefreshTokens]").ToListAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("!AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Malformed_tokens_are_rejected_without_opening_a_database_connection(string? token)
    {
        await using var provider = CreateProvider("Server=unused;Database=RefreshTokenTests;Integrated Security=True", new TestClock());
        await using var scope = provider.CreateAsyncScope();
        var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        Assert.Null(await refreshTokens.RotateAsync(token, CancellationToken.None));
        await refreshTokens.RevokeAsync("test-user", token, CancellationToken.None);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public async Task The_refresh_token_lifetime_must_be_within_the_configured_limits(int lifetimeDays)
    {
        await using var provider = CreateProvider("Server=unused;Database=RefreshTokenTests;Integrated Security=True", new TestClock(), lifetimeDays);
        await using var scope = provider.CreateAsyncScope();
        var error = Assert.Throws<OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<IRefreshTokenService>());
        Assert.Contains(error.Failures, failure => failure.StartsWith("RefreshTokens:LifetimeDays", StringComparison.Ordinal));
    }

    private static async Task<IssuedRefreshToken> IssueAsync(IRefreshTokenService refreshTokens, IdentityUser user)
    {
        Assert.NotNull(user.SecurityStamp);
        var issued = await refreshTokens.IssueAsync(user.Id, user.SecurityStamp, CancellationToken.None);
        Assert.NotNull(issued);
        return issued;
    }

    private static async Task<IdentityUser> CreateUserAsync(IServiceProvider services, string name)
    {
        var user = new IdentityUser(name) { Email = $"{name}@example.test" };
        var result = await services.GetRequiredService<UserManager<IdentityUser>>().CreateAsync(user, "Strong-test-password-123!");
        Assert.True(result.Succeeded);
        return user;
    }

    private static ServiceProvider CreateProvider(string connectionString, TestClock clock, int? lifetimeDays = null)
    {
        var settings = new Dictionary<string, string?>();
        if (lifetimeDays is { } days) settings["RefreshTokens:LifetimeDays"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(clock)
            .AddAuthInfrastructure(connectionString, configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
