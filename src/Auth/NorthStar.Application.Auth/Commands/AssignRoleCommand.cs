using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record AssignRoleCommand(string ActorUserId, string UserId, string Role) : IAuthRequest<Unit>;

public sealed class AssignRoleValidator : AbstractValidator<AssignRoleCommand>
{
    public AssignRoleValidator()
    {
        RuleFor(command => command.ActorUserId).UserId();
        RuleFor(command => command.UserId).UserId();
        RuleFor(command => command.Role).NotEmpty().MaximumLength(256);
    }
}

public sealed class AssignRoleHandler(IAuthAccounts accounts, ILogger<AssignRoleHandler>? logger = null)
    : IRequestHandler<AssignRoleCommand, Result<Unit>>
{
    private readonly ILogger<AssignRoleHandler> _logger = logger ?? NullLogger<AssignRoleHandler>.Instance;

    public async Task<Result<Unit>> Handle(AssignRoleCommand request, CancellationToken cancellationToken)
    {
        var actor = await accounts.FindAsync(request.ActorUserId, cancellationToken);
        if (actor?.Roles.Contains(AuthRoles.Admin, StringComparer.Ordinal) != true)
        {
            _logger.LogWarning(
                "Unauthorized role assignment attempt denied. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, Role={Role}",
                request.ActorUserId, request.UserId, request.Role.Trim());
            return Result<Unit>.Failure(AuthErrors.Forbidden);
        }

        var role = request.Role.Trim();
        var result = await accounts.AssignRoleAsync(request.UserId, role, cancellationToken);
        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Role assigned to user. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, Role={Role}",
                request.ActorUserId, request.UserId, role);
        }
        else
        {
            _logger.LogWarning(
                "Role assignment failed. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, Role={Role}, ErrorCodes={ErrorCodes}",
                request.ActorUserId, request.UserId, role, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
