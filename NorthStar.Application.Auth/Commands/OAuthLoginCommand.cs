using FluentValidation;
using MediatR;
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

public sealed class OAuthLoginHandler(IEnumerable<IExternalOAuthProvider> providers, IAuthAccounts accounts,
    IAccessTokenIssuer accessTokens, IRefreshTokenService refreshTokens) : IRequestHandler<OAuthLoginCommand, Result<AuthSession>>
{
    public async Task<Result<AuthSession>> Handle(OAuthLoginCommand request, CancellationToken cancellationToken)
    {
        var provider = providers.SingleOrDefault(item => string.Equals(item.Name, request.Provider, StringComparison.OrdinalIgnoreCase));
        if (provider is null) return Result<AuthSession>.Failure(AuthErrors.OAuthUnavailable);

        var identity = await provider.VerifyAsync(request.Code, request.Origin, cancellationToken);
        if (!identity.IsSuccess) return Result<AuthSession>.Failure(identity.Errors);

        var account = await accounts.AuthenticateExternalAsync(provider.Name, identity.Value, cancellationToken);
        if (!account.IsSuccess) return Result<AuthSession>.Failure(account.Errors);

        var session = await AuthSession.IssueAsync(account.Value, accessTokens, refreshTokens, cancellationToken);
        return session is null ? Result<AuthSession>.Failure(AuthErrors.InvalidOAuthCredentials) : Result<AuthSession>.Success(session);
    }
}
