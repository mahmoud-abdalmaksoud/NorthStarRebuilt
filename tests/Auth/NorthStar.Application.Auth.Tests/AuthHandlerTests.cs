using MediatR;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Commands;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Common;
using Xunit;

namespace NorthStar.Application.Auth.Tests;

public sealed class AuthHandlerTests
{
    private static readonly AuthUser Customer = new("customer-1", "customer@example.test", [AuthRoles.Customer]);
    private static readonly DateTimeOffset IssuedAt = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);
    private const string SecurityStamp = "test-session-stamp";
    private const string Password = "Long-example-password-123!";

    [Theory]
    [InlineData("no-at-sign", Password, "Email")]
    [InlineData("user@@example.test", Password, "Email")]
    [InlineData("user@example.test", "", "Password")]
    public async Task Registration_validation_rejects_invalid_input(string email, string password, string field)
    {
        var result = await new RegisterUserValidator().ValidateAsync(new RegisterUserCommand(email, password));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == field);
    }

    [Fact]
    public async Task Login_rejects_wrong_credentials_before_issuing_tokens()
    {
        var services = new TestServices { Authenticate = (_, _, _) => null };
        var handler = new LoginHandler(services, services, services);

        var result = await handler.Handle(new LoginCommand(Customer.Email, "wrong-password"), CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidCredentials, Failure(result));
    }

    [Fact]
    public async Task Login_rejects_credentials_if_session_issuance_detects_a_stale_account()
    {
        var services = new TestServices
        {
            Authenticate = (_, _, _) => new AuthenticatedAccount(Customer, SecurityStamp),
            IssueRefresh = (_, _, _) => null
        };
        var handler = new LoginHandler(services, services, services);

        var result = await handler.Handle(new LoginCommand(Customer.Email, Password), CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidCredentials, Failure(result));
    }

    [Fact]
    public async Task Login_uses_the_authenticated_account_and_returns_the_token_expirations()
    {
        using var cancellation = new CancellationTokenSource();
        var services = new TestServices
        {
            Authenticate = (email, password, token) =>
            {
                Assert.Equal(Customer.Email, email);
                Assert.Equal(Password, password);
                Assert.Equal(cancellation.Token, token);
                return new AuthenticatedAccount(Customer, SecurityStamp);
            },
            IssueRefresh = (userId, stamp, token) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal(SecurityStamp, stamp);
                Assert.Equal(cancellation.Token, token);
                return new IssuedRefreshToken("issued-refresh", IssuedAt.AddDays(30));
            },
            IssueAccess = (id, email, roles) =>
            {
                Assert.Equal(Customer.Id, id);
                Assert.Equal(Customer.Email, email);
                Assert.Equal(Customer.Roles, roles);
                return new IssuedAccessToken("issued-access", IssuedAt.AddMinutes(15));
            }
        };
        var handler = new LoginHandler(services, services, services);

        var result = await handler.Handle(new LoginCommand($" {Customer.Email} ", Password), cancellation.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal("issued-access", result.Value.AccessToken);
        Assert.Equal(IssuedAt.AddMinutes(15), result.Value.AccessTokenExpiresAt);
        Assert.Equal("issued-refresh", result.Value.RefreshToken);
        Assert.Equal(IssuedAt.AddDays(30), result.Value.RefreshTokenExpiresAt);
    }

    [Fact]
    public async Task Refresh_rejects_an_invalid_or_revoked_token_before_loading_the_account()
    {
        var services = new TestServices { Rotate = (_, _) => null };
        var handler = new RefreshTokenHandler(services, services, services);

        var result = await handler.Handle(new RefreshTokenCommand("invalid-token"), CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidSession, Failure(result));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresh_mints_access_only_for_the_verified_account_snapshot(bool snapshotStillValid)
    {
        var latestUser = Customer with { Roles = [AuthRoles.Customer, "Support"] };
        var replacement = new IssuedRefreshToken("replacement-refresh", IssuedAt.AddDays(11));
        var services = new TestServices
        {
            Rotate = (token, _) =>
            {
                Assert.Equal("presented-refresh", token);
                return new RotatedRefreshToken(Customer.Id, SecurityStamp, replacement);
            },
            Find = (id, stamp, _) =>
            {
                Assert.Equal(Customer.Id, id);
                Assert.Equal(SecurityStamp, stamp);
                return snapshotStillValid ? latestUser : null;
            }
        };
        if (snapshotStillValid)
        {
            services.IssueAccess = (_, _, roles) =>
            {
                Assert.Equal(latestUser.Roles, roles);
                return new IssuedAccessToken("refreshed-access", IssuedAt.AddMinutes(15));
            };
        }
        var handler = new RefreshTokenHandler(services, services, services);

        var result = await handler.Handle(new RefreshTokenCommand("presented-refresh"), CancellationToken.None);

        if (!snapshotStillValid)
        {
            Assert.Equal(AuthErrors.InvalidSession, Failure(result));
            return;
        }

        Assert.True(result.IsSuccess);
        Assert.Equal("refreshed-access", result.Value.AccessToken);
        Assert.Equal(replacement.Token, result.Value.RefreshToken);
        Assert.Equal(replacement.ExpiresAt, result.Value.RefreshTokenExpiresAt);
    }

    [Fact]
    public async Task Logout_revokes_a_session_using_the_callers_identity()
    {
        using var cancellation = new CancellationTokenSource();
        var revoked = false;
        var services = new TestServices
        {
            Revoke = (userId, refreshToken, token) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal("presented-refresh", refreshToken);
                Assert.Equal(cancellation.Token, token);
                revoked = true;
            }
        };

        var result = await new LogoutHandler(services).Handle(new LogoutCommand(Customer.Id, "presented-refresh"), cancellation.Token);

        Assert.True(result.IsSuccess);
        Assert.True(revoked);
    }

    [Fact]
    public async Task A_customer_cannot_lookup_another_profile_or_assign_themselves_a_role()
    {
        var services = new TestServices
        {
            Find = (id, _, _) =>
            {
                Assert.Equal(Customer.Id, id);
                return Customer;
            }
        };

        var profile = await new GetUserByIdHandler(services).Handle(new GetUserByIdQuery("other-profile", Customer.Id), CancellationToken.None);
        var role = await new AssignRoleHandler(services).Handle(new AssignRoleCommand(Customer.Id, Customer.Id, AuthRoles.Admin), CancellationToken.None);

        Assert.Equal(AuthErrors.Forbidden, Failure(profile));
        Assert.Equal(AuthErrors.Forbidden, Failure(role));
    }

    private static Error Failure<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Errors);
    }

    private sealed class TestServices : IAuthAccounts, IRefreshTokenService, IAccessTokenIssuer
    {
        public Func<string, string, CancellationToken, AuthenticatedAccount?> Authenticate { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected authentication call.");
        public Func<string, string?, CancellationToken, AuthUser?> Find { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected account lookup.");
        public Func<string, string?, CancellationToken, IssuedRefreshToken?> IssueRefresh { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected refresh token issuance.");
        public Func<string?, CancellationToken, RotatedRefreshToken?> Rotate { private get; init; } =
            (_, _) => throw new InvalidOperationException("Unexpected token rotation.");
        public Action<string, string?, CancellationToken> Revoke { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected session revocation.");
        public Func<string, string, IReadOnlyCollection<string>, IssuedAccessToken> IssueAccess { private get; set; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected access token issuance.");

        public Task<AuthenticatedAccount?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken) =>
            Task.FromResult(Authenticate(email, password, cancellationToken));
        public Task<Result<AuthenticatedAccount>> AuthenticateExternalAsync(string provider, ExternalIdentity identity,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AuthUser?> FindAsync(string userId, CancellationToken cancellationToken, string? requiredSecurityStamp) =>
            Task.FromResult(Find(userId, requiredSecurityStamp, cancellationToken));
        public Task<IssuedRefreshToken?> IssueAsync(string userId, string? securityStamp, CancellationToken cancellationToken) =>
            Task.FromResult(IssueRefresh(userId, securityStamp, cancellationToken));
        public Task<RotatedRefreshToken?> RotateAsync(string? refreshToken, CancellationToken cancellationToken) =>
            Task.FromResult(Rotate(refreshToken, cancellationToken));
        public Task RevokeAsync(string userId, string? refreshToken, CancellationToken cancellationToken)
        {
            Revoke(userId, refreshToken, cancellationToken);
            return Task.CompletedTask;
        }

        public IssuedAccessToken Issue(string userId, string email, IReadOnlyCollection<string> roles) => IssueAccess(userId, email, roles);
        public Task<Result<AuthUser>> RegisterAsync(string email, string password, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Result<Unit>> ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PasswordResetMessage?> CreatePasswordResetAsync(string email, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Result<Unit>> ResetPasswordAsync(string email, string code, string newPassword, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Result<Unit>> AssignRoleAsync(string userId, string role, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
