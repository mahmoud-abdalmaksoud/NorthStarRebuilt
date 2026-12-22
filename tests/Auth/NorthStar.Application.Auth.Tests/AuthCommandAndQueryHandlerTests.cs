using MediatR;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Commands;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Common;
using Xunit;

namespace NorthStar.Application.Auth.Tests;

public sealed class AuthCommandAndQueryHandlerTests
{
    private static readonly AuthUser Customer = new("customer-1", "customer@example.test", [AuthRoles.Customer]);
    private static readonly AuthUser Admin = new("admin-1", "admin@example.test", [AuthRoles.Admin]);
    private static readonly DateTimeOffset IssuedAt = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);
    private const string SecurityStamp = "stamp-v1";
    private const string Password = "Strong-example-password-123!";

    [Fact]
    public async Task Register_trims_email_and_returns_created_user()
    {
        var accounts = new FakeAuthAccounts
        {
            Register = (email, password, _) =>
            {
                Assert.Equal(Customer.Email, email);
                Assert.Equal(Password, password);
                return Result<AuthUser>.Success(Customer);
            }
        };

        var result = await new RegisterUserHandler(accounts)
            .Handle(new RegisterUserCommand($"  {Customer.Email}  ", Password), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(Customer, result.Value);
    }

    [Fact]
    public async Task Register_propagates_account_conflict_or_validation_errors()
    {
        var accounts = new FakeAuthAccounts
        {
            Register = (_, _, _) => Result<AuthUser>.Failure(AuthErrors.EmailConflict)
        };

        var result = await new RegisterUserHandler(accounts)
            .Handle(new RegisterUserCommand(Customer.Email, Password), CancellationToken.None);

        Assert.Equal(AuthErrors.EmailConflict, SingleError(result));
    }

    [Fact]
    public async Task Change_password_delegates_arguments_and_returns_success()
    {
        using var cts = new CancellationTokenSource();
        var accounts = new FakeAuthAccounts
        {
            ChangePassword = (userId, current, next, ct) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal(Password, current);
                Assert.Equal("New-strong-password-456!", next);
                Assert.Equal(cts.Token, ct);
                return Result<Unit>.Success(Unit.Value);
            }
        };

        var result = await new ChangePasswordHandler(accounts)
            .Handle(new ChangePasswordCommand(Customer.Id, Password, "New-strong-password-456!"), cts.Token);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Change_password_propagates_invalid_current_password_failure()
    {
        var accounts = new FakeAuthAccounts
        {
            ChangePassword = (_, _, _, _) => Result<Unit>.Failure(AuthErrors.InvalidCurrentPassword)
        };

        var result = await new ChangePasswordHandler(accounts)
            .Handle(new ChangePasswordCommand(Customer.Id, "wrong", Password), CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidCurrentPassword, SingleError(result));
    }

    [Fact]
    public async Task Forgot_password_fails_when_email_sender_is_not_configured()
    {
        var accounts = new FakeAuthAccounts();
        var sender = new FakePasswordResetEmailSender { IsConfigured = false };

        var result = await new ForgotPasswordHandler(accounts, sender)
            .Handle(new ForgotPasswordCommand(Customer.Email), CancellationToken.None);

        Assert.Equal(AuthErrors.PasswordResetUnavailable, SingleError(result));
        Assert.Empty(sender.Queued);
    }

    [Fact]
    public async Task Forgot_password_trims_email_and_queues_reset_message_when_account_exists()
    {
        var expectedMessage = new PasswordResetMessage(Customer.Email, "reset-code-123");
        var accounts = new FakeAuthAccounts
        {
            CreatePasswordReset = (email, _) =>
            {
                Assert.Equal(Customer.Email, email);
                return expectedMessage;
            }
        };
        var sender = new FakePasswordResetEmailSender { IsConfigured = true };

        var result = await new ForgotPasswordHandler(accounts, sender)
            .Handle(new ForgotPasswordCommand($" {Customer.Email} "), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedMessage, Assert.Single(sender.Queued));
    }

    [Fact]
    public async Task Forgot_password_succeeds_without_queueing_when_account_does_not_exist()
    {
        var accounts = new FakeAuthAccounts
        {
            CreatePasswordReset = (_, _) => null
        };
        var sender = new FakePasswordResetEmailSender { IsConfigured = true };

        var result = await new ForgotPasswordHandler(accounts, sender)
            .Handle(new ForgotPasswordCommand("unknown@example.test"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(sender.Queued);
    }

    [Fact]
    public async Task Reset_password_trims_email_and_propagates_success_and_failure()
    {
        var successAccounts = new FakeAuthAccounts
        {
            ResetPassword = (email, code, newPassword, _) =>
            {
                Assert.Equal(Customer.Email, email);
                Assert.Equal("reset-code", code);
                Assert.Equal(Password, newPassword);
                return Result<Unit>.Success(Unit.Value);
            }
        };

        var success = await new ResetPasswordHandler(successAccounts)
            .Handle(new ResetPasswordCommand($" {Customer.Email} ", "reset-code", Password), CancellationToken.None);
        Assert.True(success.IsSuccess);

        var failingAccounts = new FakeAuthAccounts
        {
            ResetPassword = (_, _, _, _) => Result<Unit>.Failure(AuthErrors.InvalidResetCode)
        };

        var failure = await new ResetPasswordHandler(failingAccounts)
            .Handle(new ResetPasswordCommand(Customer.Email, "expired-code", Password), CancellationToken.None);
        Assert.Equal(AuthErrors.InvalidResetCode, SingleError(failure));
    }

    [Fact]
    public async Task Logout_all_revokes_security_stamp_and_all_refresh_tokens()
    {
        using var cts = new CancellationTokenSource();
        var revokedAllUserId = string.Empty;
        var accounts = new FakeAuthAccounts
        {
            RevokeAllSessions = (userId, ct) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal(cts.Token, ct);
                return Result<Unit>.Success(Unit.Value);
            }
        };
        var refreshTokens = new FakeRefreshTokenService
        {
            RevokeAllForUser = (userId, ct) =>
            {
                Assert.Equal(cts.Token, ct);
                revokedAllUserId = userId;
            }
        };

        var result = await new LogoutAllHandler(accounts, refreshTokens)
            .Handle(new LogoutAllCommand(Customer.Id), cts.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(Customer.Id, revokedAllUserId);
    }

    [Fact]
    public async Task Logout_all_short_circuits_when_security_stamp_revocation_fails()
    {
        var accounts = new FakeAuthAccounts
        {
            RevokeAllSessions = (_, _) => Result<Unit>.Failure(AuthErrors.UserNotFound)
        };
        var refreshTokens = new FakeRefreshTokenService();

        var result = await new LogoutAllHandler(accounts, refreshTokens)
            .Handle(new LogoutAllCommand("missing-user"), CancellationToken.None);

        Assert.Equal(AuthErrors.UserNotFound, SingleError(result));
    }

    [Fact]
    public async Task OAuth_login_rejects_unknown_provider()
    {
        var handler = new OAuthLoginHandler([], new FakeAuthAccounts(), new FakeAccessTokenIssuer(), new FakeRefreshTokenService());

        var result = await handler.Handle(new OAuthLoginCommand("GitHub", "code-123", "https://app.example.test"), CancellationToken.None);

        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(result));
    }

    [Fact]
    public async Task OAuth_login_propagates_provider_verification_failure()
    {
        var provider = new FakeOAuthProvider("Google", (_, _, _) => Result<ExternalIdentity>.Failure(AuthErrors.OAuthRequestForbidden));
        var handler = new OAuthLoginHandler([provider], new FakeAuthAccounts(), new FakeAccessTokenIssuer(), new FakeRefreshTokenService());

        var result = await handler.Handle(new OAuthLoginCommand("google", "code-123", "https://evil.example.test"), CancellationToken.None);

        Assert.Equal(AuthErrors.OAuthRequestForbidden, SingleError(result));
    }

    [Fact]
    public async Task OAuth_login_propagates_external_account_authentication_failure()
    {
        var provider = new FakeOAuthProvider("Google", (_, _, _) => Result<ExternalIdentity>.Success(new ExternalIdentity("sub-1", Customer.Email)));
        var accounts = new FakeAuthAccounts
        {
            AuthenticateExternal = (_, _, _) => Result<AuthenticatedAccount>.Failure(AuthErrors.RegistrationUnavailable)
        };
        var handler = new OAuthLoginHandler([provider], accounts, new FakeAccessTokenIssuer(), new FakeRefreshTokenService());

        var result = await handler.Handle(new OAuthLoginCommand("Google", "code-123", "https://app.example.test"), CancellationToken.None);

        Assert.Equal(AuthErrors.RegistrationUnavailable, SingleError(result));
    }

    [Fact]
    public async Task OAuth_login_returns_invalid_oauth_credentials_when_session_issuance_returns_null()
    {
        var provider = new FakeOAuthProvider("Google", (_, _, _) => Result<ExternalIdentity>.Success(new ExternalIdentity("sub-1", Customer.Email)));
        var accounts = new FakeAuthAccounts
        {
            AuthenticateExternal = (_, _, _) => Result<AuthenticatedAccount>.Success(new AuthenticatedAccount(Customer, SecurityStamp))
        };
        var refreshTokens = new FakeRefreshTokenService { Issue = (_, _, _) => null };
        var handler = new OAuthLoginHandler([provider], accounts, new FakeAccessTokenIssuer(), refreshTokens);

        var result = await handler.Handle(new OAuthLoginCommand("Google", "code-123", "https://app.example.test"), CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidOAuthCredentials, SingleError(result));
    }

    [Fact]
    public async Task OAuth_login_matches_provider_case_insensitively_and_issues_session()
    {
        var externalIdentity = new ExternalIdentity("google-sub-42", Customer.Email);
        var provider = new FakeOAuthProvider("Google", (code, origin, _) =>
        {
            Assert.Equal("auth-code", code);
            Assert.Equal("https://app.example.test", origin);
            return Result<ExternalIdentity>.Success(externalIdentity);
        });
        var accounts = new FakeAuthAccounts
        {
            AuthenticateExternal = (providerName, identity, _) =>
            {
                Assert.Equal("Google", providerName);
                Assert.Equal(externalIdentity, identity);
                return Result<AuthenticatedAccount>.Success(new AuthenticatedAccount(Customer, SecurityStamp));
            }
        };
        var refreshTokens = new FakeRefreshTokenService
        {
            Issue = (userId, stamp, _) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal(SecurityStamp, stamp);
                return new IssuedRefreshToken("oauth-refresh", IssuedAt.AddDays(30));
            }
        };
        var accessTokens = new FakeAccessTokenIssuer
        {
            IssueAccess = (id, email, roles) =>
            {
                Assert.Equal(Customer.Id, id);
                Assert.Equal(Customer.Email, email);
                Assert.Equal(Customer.Roles, roles);
                return new IssuedAccessToken("oauth-access", IssuedAt.AddMinutes(15));
            }
        };

        var result = await new OAuthLoginHandler([provider], accounts, accessTokens, refreshTokens)
            .Handle(new OAuthLoginCommand("gOoGlE", "auth-code", "https://app.example.test"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("oauth-access", result.Value.AccessToken);
        Assert.Equal("oauth-refresh", result.Value.RefreshToken);
    }

    [Fact]
    public async Task Assign_role_denies_unknown_actor_without_calling_assign()
    {
        var accounts = new FakeAuthAccounts { Find = (_, _, _) => null };

        var result = await new AssignRoleHandler(accounts)
            .Handle(new AssignRoleCommand("missing-actor", Customer.Id, AuthRoles.Admin), CancellationToken.None);

        Assert.Equal(AuthErrors.Forbidden, SingleError(result));
    }

    [Fact]
    public async Task Assign_role_allows_admin_trims_role_and_propagates_errors()
    {
        var successAccounts = new FakeAuthAccounts
        {
            Find = (id, _, _) => id == Admin.Id ? Admin : null,
            AssignRole = (userId, role, _) =>
            {
                Assert.Equal(Customer.Id, userId);
                Assert.Equal(AuthRoles.Admin, role);
                return Result<Unit>.Success(Unit.Value);
            }
        };

        var ok = await new AssignRoleHandler(successAccounts)
            .Handle(new AssignRoleCommand(Admin.Id, Customer.Id, $" {AuthRoles.Admin} "), CancellationToken.None);
        Assert.True(ok.IsSuccess);

        var failingAccounts = new FakeAuthAccounts
        {
            Find = (id, _, _) => id == Admin.Id ? Admin : null,
            AssignRole = (_, _, _) => Result<Unit>.Failure(AuthErrors.RoleNotFound)
        };

        var failed = await new AssignRoleHandler(failingAccounts)
            .Handle(new AssignRoleCommand(Admin.Id, Customer.Id, "NonExistentRole"), CancellationToken.None);
        Assert.Equal(AuthErrors.RoleNotFound, SingleError(failed));
    }

    [Fact]
    public async Task Get_current_user_returns_user_or_not_found()
    {
        var found = await new GetCurrentUserHandler(new FakeAuthAccounts { Find = (_, _, _) => Customer })
            .Handle(new GetCurrentUserQuery(Customer.Id), CancellationToken.None);
        Assert.True(found.IsSuccess);
        Assert.Equal(Customer, found.Value);

        var missing = await new GetCurrentUserHandler(new FakeAuthAccounts { Find = (_, _, _) => null })
            .Handle(new GetCurrentUserQuery("missing"), CancellationToken.None);
        Assert.Equal(AuthErrors.UserNotFound, SingleError(missing));
    }

    [Fact]
    public async Task Get_user_by_id_allows_self_lookup_and_admin_lookup_and_rejects_unknown_actor()
    {
        var findCalls = 0;
        var selfAccounts = new FakeAuthAccounts
        {
            Find = (id, _, _) =>
            {
                findCalls++;
                Assert.Equal(Customer.Id, id);
                return Customer;
            }
        };

        var selfResult = await new GetUserByIdHandler(selfAccounts)
            .Handle(new GetUserByIdQuery(Customer.Id, Customer.Id), CancellationToken.None);
        Assert.True(selfResult.IsSuccess);
        Assert.Equal(Customer, selfResult.Value);
        Assert.Equal(1, findCalls);

        var adminAccounts = new FakeAuthAccounts
        {
            Find = (id, _, _) => id == Admin.Id ? Admin : id == Customer.Id ? Customer : null
        };

        var adminFound = await new GetUserByIdHandler(adminAccounts)
            .Handle(new GetUserByIdQuery(Customer.Id, Admin.Id), CancellationToken.None);
        Assert.True(adminFound.IsSuccess);
        Assert.Equal(Customer, adminFound.Value);

        var adminMissingTarget = await new GetUserByIdHandler(adminAccounts)
            .Handle(new GetUserByIdQuery("unknown-user", Admin.Id), CancellationToken.None);
        Assert.Equal(AuthErrors.UserNotFound, SingleError(adminMissingTarget));

        var unknownActor = await new GetUserByIdHandler(new FakeAuthAccounts { Find = (_, _, _) => null })
            .Handle(new GetUserByIdQuery(Customer.Id, "unknown-actor"), CancellationToken.None);
        Assert.Equal(AuthErrors.Forbidden, SingleError(unknownActor));
    }

    private static Error SingleError<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Errors);
    }

    private sealed class FakePasswordResetEmailSender : IPasswordResetEmailSender
    {
        public bool IsConfigured { get; init; }
        public List<PasswordResetMessage> Queued { get; } = [];

        public Task QueueAsync(PasswordResetMessage message, CancellationToken cancellationToken)
        {
            Queued.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeOAuthProvider(
        string name,
        Func<string, string, CancellationToken, Result<ExternalIdentity>> verify) : IExternalOAuthProvider
    {
        public string Name => name;

        public Task<Result<ExternalIdentity>> VerifyAsync(string code, string origin, CancellationToken cancellationToken) =>
            Task.FromResult(verify(code, origin, cancellationToken));
    }

    private sealed class FakeAccessTokenIssuer : IAccessTokenIssuer
    {
        public Func<string, string, IReadOnlyCollection<string>, IssuedAccessToken> IssueAccess { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected access token issuance.");

        public IssuedAccessToken Issue(string userId, string email, IReadOnlyCollection<string> roles) =>
            IssueAccess(userId, email, roles);
    }

    private sealed class FakeRefreshTokenService : IRefreshTokenService
    {
        public Func<string, string?, CancellationToken, IssuedRefreshToken?> Issue { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected refresh token issuance.");
        public Action<string, CancellationToken> RevokeAllForUser { private get; init; } =
            (_, _) => throw new InvalidOperationException("Unexpected revoke-all call.");

        public Task<IssuedRefreshToken?> IssueAsync(string userId, string? securityStamp, CancellationToken cancellationToken) =>
            Task.FromResult(Issue(userId, securityStamp, cancellationToken));
        public Task<RotatedRefreshToken?> RotateAsync(string? refreshToken, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected rotate call.");
        public Task RevokeAsync(string userId, string? refreshToken, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected revoke call.");
        public Task RevokeAllForUserAsync(string userId, CancellationToken cancellationToken)
        {
            RevokeAllForUser(userId, cancellationToken);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAuthAccounts : IAuthAccounts
    {
        public Func<string, string, CancellationToken, Result<AuthUser>> Register { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected RegisterAsync call.");
        public Func<string, string?, CancellationToken, AuthUser?> Find { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected FindAsync call.");
        public Func<string, string, string, CancellationToken, Result<Unit>> ChangePassword { private get; init; } =
            (_, _, _, _) => throw new InvalidOperationException("Unexpected ChangePasswordAsync call.");
        public Func<string, CancellationToken, PasswordResetMessage?> CreatePasswordReset { private get; init; } =
            (_, _) => throw new InvalidOperationException("Unexpected CreatePasswordResetAsync call.");
        public Func<string, string, string, CancellationToken, Result<Unit>> ResetPassword { private get; init; } =
            (_, _, _, _) => throw new InvalidOperationException("Unexpected ResetPasswordAsync call.");
        public Func<string, string, CancellationToken, Result<Unit>> AssignRole { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected AssignRoleAsync call.");
        public Func<string, CancellationToken, Result<Unit>> RevokeAllSessions { private get; init; } =
            (_, _) => throw new InvalidOperationException("Unexpected RevokeAllSessionsAsync call.");
        public Func<string, ExternalIdentity, CancellationToken, Result<AuthenticatedAccount>> AuthenticateExternal { private get; init; } =
            (_, _, _) => throw new InvalidOperationException("Unexpected AuthenticateExternalAsync call.");

        public Task<Result<AuthUser>> RegisterAsync(string email, string password, CancellationToken cancellationToken) =>
            Task.FromResult(Register(email, password, cancellationToken));
        public Task<AuthenticatedAccount?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected AuthenticateAsync call.");
        public Task<Result<AuthenticatedAccount>> AuthenticateExternalAsync(string provider, ExternalIdentity identity, CancellationToken cancellationToken) =>
            Task.FromResult(AuthenticateExternal(provider, identity, cancellationToken));
        public Task<AuthUser?> FindAsync(string userId, CancellationToken cancellationToken, string? requiredSecurityStamp = null) =>
            Task.FromResult(Find(userId, requiredSecurityStamp, cancellationToken));
        public Task<Result<Unit>> ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken cancellationToken) =>
            Task.FromResult(ChangePassword(userId, currentPassword, newPassword, cancellationToken));
        public Task<PasswordResetMessage?> CreatePasswordResetAsync(string email, CancellationToken cancellationToken) =>
            Task.FromResult(CreatePasswordReset(email, cancellationToken));
        public Task<Result<Unit>> ResetPasswordAsync(string email, string code, string newPassword, CancellationToken cancellationToken) =>
            Task.FromResult(ResetPassword(email, code, newPassword, cancellationToken));
        public Task<Result<Unit>> AssignRoleAsync(string userId, string role, CancellationToken cancellationToken) =>
            Task.FromResult(AssignRole(userId, role, cancellationToken));
        public Task<Result<Unit>> RevokeAllSessionsAsync(string userId, CancellationToken cancellationToken) =>
            Task.FromResult(RevokeAllSessions(userId, cancellationToken));
    }
}
