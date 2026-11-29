using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record RefreshTokenCommand(string RefreshToken) : IAuthRequest<AuthSession>;

public sealed class RefreshTokenValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenValidator() => RuleFor(command => command.RefreshToken).RefreshToken();
}

public sealed class RefreshTokenHandler(
    IAuthAccounts accounts,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenService refreshTokens,
    ILogger<RefreshTokenHandler>? logger = null)
    : IRequestHandler<RefreshTokenCommand, Result<AuthSession>>
{
    private readonly ILogger<RefreshTokenHandler> _logger = logger ?? NullLogger<RefreshTokenHandler>.Instance;

    public async Task<Result<AuthSession>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var rotation = await refreshTokens.RotateAsync(request.RefreshToken, cancellationToken);
        if (rotation is null)
        {
            _logger.LogWarning("Refresh token rotation rejected due to invalid, expired, or reused token.");
            return Result<AuthSession>.Failure(AuthErrors.InvalidSession);
        }

        var user = await accounts.FindAsync(rotation.UserId, cancellationToken, rotation.SecurityStamp);
        if (user is null)
        {
            _logger.LogWarning("Refresh token rotation failed because user account or security stamp is no longer valid. SubjectId={SubjectId}",
                rotation.UserId);
            return Result<AuthSession>.Failure(AuthErrors.InvalidSession);
        }

        var access = accessTokens.Issue(user.Id, user.Email, user.Roles);
        _logger.LogInformation("Authentication session refreshed. SubjectId={SubjectId}", user.Id);
        return Result<AuthSession>.Success(new AuthSession(access, rotation.RefreshToken));
    }
}
