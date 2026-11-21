using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record LoginCommand(string Email, string Password) : IAuthRequest<AuthSession>;

public sealed class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(command => command.Email).Email();
        RuleFor(command => command.Password).NotEmpty();
    }
}

public sealed class LoginHandler(IAuthAccounts accounts, IAccessTokenIssuer accessTokens, IRefreshTokenService refreshTokens)
    : IRequestHandler<LoginCommand, Result<AuthSession>>
{
    public async Task<Result<AuthSession>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var account = await accounts.AuthenticateAsync(request.Email.Trim(), request.Password, cancellationToken);
        if (account is null) return Result<AuthSession>.Failure(AuthErrors.InvalidCredentials);

        var session = await AuthSession.IssueAsync(account, accessTokens, refreshTokens, cancellationToken);
        return session is null ? Result<AuthSession>.Failure(AuthErrors.InvalidCredentials) : Result<AuthSession>.Success(session);
    }
}
