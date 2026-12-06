using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record LoginCommand(string Email, string Password) : IAuthRequest<AuthSession>;

public sealed class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(command => command.Email).Email();
        RuleFor(command => command.Password).NotEmpty().MaximumLength(128);
    }
}

public sealed class LoginHandler(
    IAuthAccounts accounts,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenService refreshTokens,
    ILogger<LoginHandler>? logger = null)
    : IRequestHandler<LoginCommand, Result<AuthSession>>
{
    private readonly ILogger<LoginHandler> _logger = logger ?? NullLogger<LoginHandler>.Instance;

    public async Task<Result<AuthSession>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var account = await accounts.AuthenticateAsync(request.Email.Trim(), request.Password, cancellationToken);
        if (account is null)
        {
            _logger.LogWarning(
                "Authentication failed due to invalid credentials or locked account. MaskedEmail={MaskedEmail}",
                LogDataMasker.MaskEmail(request.Email));
            return Result<AuthSession>.Failure(AuthErrors.InvalidCredentials);
        }

        var session = await AuthSession.IssueAsync(account, accessTokens, refreshTokens, cancellationToken);
        if (session is null)
        {
            _logger.LogWarning("Session issuance failed after credential verification for SubjectId={SubjectId}.", account.User.Id);
            return Result<AuthSession>.Failure(AuthErrors.InvalidCredentials);
        }

        _logger.LogInformation("User authenticated successfully. SubjectId={SubjectId}, RoleCount={RoleCount}",
            account.User.Id, account.User.Roles.Count);
        return Result<AuthSession>.Success(session);
    }
}
