using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record RefreshTokenCommand(string RefreshToken) : IAuthRequest<AuthSession>;

public sealed class RefreshTokenValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenValidator() => RuleFor(command => command.RefreshToken).RefreshToken();
}

public sealed class RefreshTokenHandler(IAuthAccounts accounts, IAccessTokenIssuer accessTokens, IRefreshTokenService refreshTokens)
    : IRequestHandler<RefreshTokenCommand, Result<AuthSession>>
{
    public async Task<Result<AuthSession>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var rotation = await refreshTokens.RotateAsync(request.RefreshToken, cancellationToken);
        if (rotation is null) return Result<AuthSession>.Failure(AuthErrors.InvalidSession);

        var user = await accounts.FindAsync(rotation.UserId, cancellationToken, rotation.SecurityStamp);
        if (user is null) return Result<AuthSession>.Failure(AuthErrors.InvalidSession);

        var access = accessTokens.Issue(user.Id, user.Email, user.Roles);
        return Result<AuthSession>.Success(new AuthSession(access, rotation.RefreshToken));
    }
}
