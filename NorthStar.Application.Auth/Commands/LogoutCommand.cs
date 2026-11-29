using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class LogoutHandler(IRefreshTokenService refreshTokens, ILogger<LogoutHandler>? logger = null)
    : IRequestHandler<LogoutCommand, Result<Unit>>
{
    private readonly ILogger<LogoutHandler> _logger = logger ?? NullLogger<LogoutHandler>.Instance;

    public async Task<Result<Unit>> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        await refreshTokens.RevokeAsync(request.UserId, request.RefreshToken, cancellationToken);
        _logger.LogInformation("User session logged out and refresh token revoked. SubjectId={SubjectId}", request.UserId);
        return Result<Unit>.Success(Unit.Value);
    }
}
