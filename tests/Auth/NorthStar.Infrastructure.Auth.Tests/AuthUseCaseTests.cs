using System.Security.Cryptography;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Commands;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Common;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

[CollectionDefinition(Name)]
public sealed class AuthSqlCollection : ICollectionFixture<AuthUseCaseFixture>
{
    public const string Name = "AuthSql";
}

public sealed class AuthUseCaseFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private bool _schemaMigrated;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        await EnsureAuthMigratedAsync();
    }

    internal async Task EnsureAuthMigratedAsync()
    {
        if (_schemaMigrated)
            return;

        await using var provider = AuthUseCaseTests.CreateProviderInternal(Database.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<AuthProvisioning>().ProvisionRolesAsync(CancellationToken.None);
        _schemaMigrated = true;
    }

    internal async Task<SqlServerTestDatabase> ResetAsync(ServiceProvider provider, bool provisionAdmin = false, string adminPassword = "")
    {
        await EnsureAuthMigratedAsync();
        await Database.ResetDataAsync("auth.AspNetRoles");
        if (provisionAdmin)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuthProvisioning>()
                .ProvisionAdminAsync("admin@example.test", adminPassword, CancellationToken.None);
        }
        return Database;
    }

    internal async Task<SqlServerTestDatabase> ResetAllDataAsync()
    {
        await EnsureAuthMigratedAsync();
        await Database.ResetDataAsync();
        return Database;
    }

    internal async Task<SqlServerTestDatabase> ResetToEmptySchemaAsync()
    {
        await Database.ResetSchemaAsync();
        _schemaMigrated = false;
        return Database;
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

[Collection(AuthSqlCollection.Name)]
public sealed class AuthUseCaseTests(AuthUseCaseFixture shared)
{
    private const string Email = "customer@example.test";
    private const string Password = "Strong-test-password-123!";
    private const string ChangedPassword = "Different-test-password-456!";
    private const string ResetPassword = "Recovered-test-password-789!";

    [Fact]
    public async Task Validation_and_unconfigured_reset_delivery_return_errors_without_database_access()
    {
        await using var provider = CreateProvider("Server=unused;Database=AuthApplicationTests;Integrated Security=True");

        var invalid = await SendAsync(provider, new RegisterUserCommand("invalid-address", ""));
        Assert.False(invalid.IsSuccess);
        Assert.Equal(2, invalid.Errors.Count);
        Assert.All(invalid.Errors, error => Assert.Equal("auth.validation", error.Code));

        Assert.Equal(AuthErrors.PasswordResetUnavailable,
            Failure(await SendAsync(provider, new ForgotPasswordCommand(Email))));
    }

    [SqlServerFact]
    public async Task Registration_is_customer_only_and_login_issues_usable_tokens_and_enforces_lockout()
    {
        await using var provider = CreateProvider(shared.Database.ConnectionString);
        await shared.ResetAsync(provider);

        Assert.Equal(AuthErrors.InvalidPassword,
            Failure(await SendAsync(provider, new RegisterUserCommand(Email, "weak-password"))));
        var registrations = await Task.WhenAll(
            SendAsync(provider, new RegisterUserCommand(Email, Password)),
            SendAsync(provider, new RegisterUserCommand(Email.ToUpperInvariant(), Password)));
        var customer = Success(Assert.Single(registrations, result => result.IsSuccess));
        Assert.Equal([AuthRoles.Customer], customer.Roles);
        Assert.Equal(AuthErrors.EmailConflict, Failure(Assert.Single(registrations, result => !result.IsSuccess)));

        var session = Success(await SendAsync(provider, new LoginCommand(Email, Password)));
        var accessToken = new JsonWebToken(session.AccessToken);
        Assert.Equal(customer.Id, accessToken.Subject);
        Assert.Equal(AuthRoles.Customer, Assert.Single(accessToken.Claims, claim => claim.Type == "role").Value);

        var rotated = Success(await SendAsync(provider, new RefreshTokenCommand(session.RefreshToken)));
        Assert.NotEqual(session.RefreshToken, rotated.RefreshToken);
        Assert.Equal(session.RefreshTokenExpiresAt, rotated.RefreshTokenExpiresAt);
        Assert.True((await SendAsync(provider, new LogoutCommand(customer.Id, rotated.RefreshToken))).IsSuccess);
        Assert.Equal(AuthErrors.InvalidSession,
            Failure(await SendAsync(provider, new RefreshTokenCommand(rotated.RefreshToken))));

        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(AuthErrors.InvalidCredentials, Failure(await SendAsync(provider, new LoginCommand(Email, "wrong-password"))));
        Assert.Equal(AuthErrors.InvalidCredentials, Failure(await SendAsync(provider, new LoginCommand(Email, Password))));
        Assert.Equal(AuthErrors.InvalidCredentials,
            Failure(await SendAsync(provider, new LoginCommand("unknown@example.test", Password))));
    }

    [SqlServerFact]
    public async Task User_lookup_enforces_ownership_and_role_assignment_requires_a_current_admin()
    {
        await using var provider = CreateProvider(shared.Database.ConnectionString);
        await shared.ResetAsync(provider, provisionAdmin: true, adminPassword: Password);
        var owner = Success(await SendAsync(provider, new RegisterUserCommand(Email, Password)));
        var other = Success(await SendAsync(provider, new RegisterUserCommand("another@example.test", Password)));
        var priorSession = Success(await SendAsync(provider, new LoginCommand(Email, Password)));
        var admin = Success(await SendAsync(provider, new LoginCommand("admin@example.test", Password)));
        var adminId = new JsonWebToken(admin.AccessToken).Subject;

        Assert.Equal(owner.Id, Success(await SendAsync(provider, new GetCurrentUserQuery(owner.Id))).Id);
        Assert.Equal(owner.Id, Success(await SendAsync(provider, new GetUserByIdQuery(owner.Id, owner.Id))).Id);
        Assert.Equal(AuthErrors.Forbidden, Failure(await SendAsync(provider, new GetUserByIdQuery(other.Id, owner.Id))));
        Assert.Equal(other.Id, Success(await SendAsync(provider, new GetUserByIdQuery(other.Id, adminId))).Id);
        Assert.Equal(AuthErrors.UserNotFound, Failure(await SendAsync(provider, new GetUserByIdQuery("missing", adminId))));

        Assert.Equal(AuthErrors.Forbidden, Failure(await SendAsync(provider, new AssignRoleCommand(owner.Id, owner.Id, AuthRoles.Admin))));
        Assert.Equal(AuthErrors.RoleNotFound, Failure(await SendAsync(provider, new AssignRoleCommand(adminId, owner.Id, "unknown"))));
        await using var sessionScope = provider.CreateAsyncScope();
        var tokens = sessionScope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        var rotation = await tokens.RotateAsync(priorSession.RefreshToken, CancellationToken.None);
        Assert.NotNull(rotation);

        Assert.True((await SendAsync(provider, new AssignRoleCommand(adminId, owner.Id, AuthRoles.Admin))).IsSuccess);
        Assert.True((await SendAsync(provider, new AssignRoleCommand(adminId, owner.Id, AuthRoles.Admin))).IsSuccess);
        Assert.Equal([AuthRoles.Admin, AuthRoles.Customer], Success(await SendAsync(provider, new GetCurrentUserQuery(owner.Id))).Roles);
        var accounts = sessionScope.ServiceProvider.GetRequiredService<IAuthAccounts>();
        Assert.Null(await accounts.FindAsync(rotation.UserId, CancellationToken.None, rotation.SecurityStamp));
        Assert.Equal(AuthErrors.InvalidSession, Failure(await SendAsync(provider, new RefreshTokenCommand(rotation.RefreshToken.Token))));
    }

    [SqlServerFact]
    public async Task Password_change_and_reset_invalidate_sessions_and_reset_codes_are_single_use()
    {
        var sender = new RecordingResetEmailSender();
        await using var provider = CreateProvider(shared.Database.ConnectionString, sender);
        await shared.ResetAsync(provider);
        var user = Success(await SendAsync(provider, new RegisterUserCommand(Email, Password)));
        var beforeChange = Success(await SendAsync(provider, new LoginCommand(Email, Password)));

        Assert.Equal(AuthErrors.InvalidCurrentPassword,
            Failure(await SendAsync(provider, new ChangePasswordCommand(user.Id, "wrong-password", ChangedPassword))));
        Assert.True((await SendAsync(provider, new ChangePasswordCommand(user.Id, Password, ChangedPassword))).IsSuccess);
        Assert.Equal(AuthErrors.InvalidSession, Failure(await SendAsync(provider, new RefreshTokenCommand(beforeChange.RefreshToken))));
        Assert.Equal(AuthErrors.InvalidCredentials, Failure(await SendAsync(provider, new LoginCommand(Email, Password))));
        var beforeReset = Success(await SendAsync(provider, new LoginCommand(Email, ChangedPassword)));

        Assert.True((await SendAsync(provider, new ForgotPasswordCommand("unknown@example.test"))).IsSuccess);
        Assert.Empty(sender.Messages);
        Assert.True((await SendAsync(provider, new ForgotPasswordCommand(Email))).IsSuccess);
        var message = Assert.Single(sender.Messages);
        Assert.Equal(Email, message.Email);

        Assert.Equal(AuthErrors.InvalidResetCode,
            Failure(await SendAsync(provider, new ResetPasswordCommand(Email, "invalid!", ResetPassword))));
        Assert.True((await SendAsync(provider, new ResetPasswordCommand(Email, message.Code, ResetPassword))).IsSuccess);
        Assert.Equal(AuthErrors.InvalidResetCode,
            Failure(await SendAsync(provider, new ResetPasswordCommand(Email, message.Code, Password))));
        Assert.Equal(AuthErrors.InvalidSession, Failure(await SendAsync(provider, new RefreshTokenCommand(beforeReset.RefreshToken))));
        Assert.Equal(AuthErrors.InvalidCredentials, Failure(await SendAsync(provider, new LoginCommand(Email, ChangedPassword))));
        Assert.True((await SendAsync(provider, new LoginCommand(Email, ResetPassword))).IsSuccess);
    }

    internal static ServiceProvider CreateProviderInternal(string connectionString) => CreateProvider(connectionString);

    [Fact]
    public async Task ProvisionStaffAsync_refuses_to_promote_existing_non_staff_customer()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        await using var provider = CreateProvider(shared.Database.ConnectionString);
        await shared.ResetAsync(provider);

        _ = Success(await SendAsync(provider, new RegisterUserCommand("preexisting@example.test", Password)));

        await using var scope = provider.CreateAsyncScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provisioning.ProvisionStaffAsync("preexisting@example.test", ChangedPassword, "Operator", cancellationToken: CancellationToken.None));
    }

    private static async Task InitializeAsync(ServiceProvider provider, bool provisionAdmin = false)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
        await provisioning.ProvisionRolesAsync(CancellationToken.None);
        if (provisionAdmin) await provisioning.ProvisionAdminAsync("admin@example.test", Password, CancellationToken.None);
    }

    private static ServiceProvider CreateProvider(string connection, IPasswordResetEmailSender? emailSender = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "Test.Api",
            ["Jwt:Audience"] = "Test.Client",
            ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }).Build();
        var services = new ServiceCollection().AddLogging();
        if (emailSender is not null) services.AddSingleton(emailSender);
        services.AddAuthApplication().AddAuthInfrastructure(connection, configuration).AddAccessTokenIssuance(configuration);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static async Task<Result<T>> SendAsync<T>(ServiceProvider provider, IAuthRequest<T> request)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private static T Success<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, string.Join(", ", result.Errors.Select(error => error.Code)));
        return result.Value;
    }

    private static Error Failure<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Errors);
    }

    private sealed class RecordingResetEmailSender : IPasswordResetEmailSender
    {
        public bool IsConfigured => true;
        public List<PasswordResetMessage> Messages { get; } = [];

        public Task QueueAsync(PasswordResetMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
