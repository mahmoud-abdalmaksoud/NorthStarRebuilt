using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record LogoutAllCommand(string UserId) : IAuthRequest<Unit>;

public sealed class LogoutAllValidator : AbstractValidator<LogoutAllCommand>
{
    public LogoutAllValidator() => RuleFor(command => command.UserId).UserId();
}

public sealed class LogoutAllHandler(
    IAuthAccounts accounts,
    IRefreshTokenService refreshTokens,
    ILogger<LogoutAllHandler>? logger = null)
    : IRequestHandler<LogoutAllCommand, Result<Unit>>
{
    private readonly ILogger<LogoutAllHandler> _logger = logger ?? NullLogger<LogoutAllHandler>.Instance;

    public async Task<Result<Unit>> Handle(LogoutAllCommand request, CancellationToken cancellationToken)
    {
        var stampResult = await accounts.RevokeAllSessionsAsync(request.UserId, cancellationToken);
        if (!stampResult.IsSuccess)
            return stampResult;

        await refreshTokens.RevokeAllForUserAsync(request.UserId, cancellationToken);
        _logger.LogInformation("All sessions revoked for user. SubjectId={SubjectId}", request.UserId);
        return Result<Unit>.Success(Unit.Value);
    }
}
