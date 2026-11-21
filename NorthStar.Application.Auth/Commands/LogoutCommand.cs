using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record LogoutCommand(string UserId, string RefreshToken) : IAuthRequest<Unit>;

public sealed class LogoutValidator : AbstractValidator<LogoutCommand>
{
    public LogoutValidator()
    {
        RuleFor(command => command.UserId).UserId();
        RuleFor(command => command.RefreshToken).RefreshToken();
    }
}

public sealed class LogoutHandler(IRefreshTokenService refreshTokens) : IRequestHandler<LogoutCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        await refreshTokens.RevokeAsync(request.UserId, request.RefreshToken, cancellationToken);
        return Result<Unit>.Success(Unit.Value);
    }
}
