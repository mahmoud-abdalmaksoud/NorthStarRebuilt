using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Queries;

public sealed record GetUserByIdQuery(string UserId, string ActorUserId) : IAuthRequest<AuthUser>;

public sealed class GetUserByIdValidator : AbstractValidator<GetUserByIdQuery>
{
    public GetUserByIdValidator()
    {
        RuleFor(query => query.UserId).UserId();
        RuleFor(query => query.ActorUserId).UserId();
    }
}

public sealed class GetUserByIdHandler(IAuthAccounts accounts) : IRequestHandler<GetUserByIdQuery, Result<AuthUser>>
{
    public async Task<Result<AuthUser>> Handle(GetUserByIdQuery request, CancellationToken cancellationToken)
    {
        if (!string.Equals(request.UserId, request.ActorUserId, StringComparison.Ordinal))
        {
            var actor = await accounts.FindAsync(request.ActorUserId, cancellationToken);
            if (actor?.Roles.Contains(AuthRoles.Admin, StringComparer.Ordinal) != true)
                return Result<AuthUser>.Failure(AuthErrors.Forbidden);
        }

        var user = await accounts.FindAsync(request.UserId, cancellationToken);
        return user is null ? Result<AuthUser>.Failure(AuthErrors.UserNotFound) : Result<AuthUser>.Success(user);
    }
}
