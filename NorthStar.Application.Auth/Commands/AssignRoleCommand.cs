using FluentValidation;
using MediatR;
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

public sealed class AssignRoleHandler(IAuthAccounts accounts) : IRequestHandler<AssignRoleCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(AssignRoleCommand request, CancellationToken cancellationToken)
    {
        var actor = await accounts.FindAsync(request.ActorUserId, cancellationToken);
        if (actor?.Roles.Contains(AuthRoles.Admin, StringComparer.Ordinal) != true)
            return Result<Unit>.Failure(AuthErrors.Forbidden);

        return await accounts.AssignRoleAsync(request.UserId, request.Role.Trim(), cancellationToken);
    }
}
