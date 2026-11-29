using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed class OAuthLoginCommand(string provider, string code, string origin) : IAuthRequest<AuthSession>
{
    public string Provider { get; } = provider;
    public string Code { get; } = code;
    public string Origin { get; } = origin;
}

public sealed class OAuthLoginValidator : AbstractValidator<OAuthLoginCommand>
{
    public OAuthLoginValidator() => RuleFor(command => command.Code).NotEmpty().MaximumLength(4096);
}

public sealed class OAuthLoginHandler(
    IEnumerable<IExternalOAuthProvider> providers,
    IAuthAccounts accounts,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenService refreshTokens,
    ILogger<OAuthLoginHandler>? logger = null) : IRequestHandler<OAuthLoginCommand, Result<AuthSession>>
{
    private readonly ILogger<OAuthLoginHandler> _logger = logger ?? NullLogger<OAuthLoginHandler>.Instance;

    public async Task<Result<AuthSession>> Handle(OAuthLoginCommand request, CancellationToken cancellationToken)
    {
        var provider = providers.SingleOrDefault(item => string.Equals(item.Name, request.Provider, StringComparison.OrdinalIgnoreCase));
        if (provider is null)
        {
            _logger.LogWarning("External OAuth login attempted with unavailable provider. OAuthProvider={OAuthProvider}", request.Provider);
            return Result<AuthSession>.Failure(AuthErrors.OAuthUnavailable);
        }

        var identity = await provider.VerifyAsync(request.Code, request.Origin, cancellationToken);
        if (!identity.IsSuccess)
        {
            _logger.LogWarning("External OAuth verification failed. OAuthProvider={OAuthProvider}, ErrorCodes={ErrorCodes}",
                provider.Name, string.Join(",", identity.Errors.Select(e => e.Code)));
            return Result<AuthSession>.Failure(identity.Errors);
        }

        var account = await accounts.AuthenticateExternalAsync(provider.Name, identity.Value, cancellationToken);
        if (!account.IsSuccess)
        {
            _logger.LogWarning("External OAuth account authentication failed. OAuthProvider={OAuthProvider}, ErrorCodes={ErrorCodes}",
                provider.Name, string.Join(",", account.Errors.Select(e => e.Code)));
            return Result<AuthSession>.Failure(account.Errors);
        }

        var session = await AuthSession.IssueAsync(account.Value, accessTokens, refreshTokens, cancellationToken);
        if (session is null)
        {
            _logger.LogWarning("External OAuth session issuance failed. OAuthProvider={OAuthProvider}, SubjectId={SubjectId}",
                provider.Name, account.Value.User.Id);
            return Result<AuthSession>.Failure(AuthErrors.InvalidOAuthCredentials);
        }

        _logger.LogInformation("External OAuth authentication succeeded. OAuthProvider={OAuthProvider}, SubjectId={SubjectId}",
            provider.Name, account.Value.User.Id);
        return Result<AuthSession>.Success(session);
    }
}
