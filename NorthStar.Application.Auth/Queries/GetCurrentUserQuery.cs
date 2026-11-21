using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Queries;

public sealed record GetCurrentUserQuery(string UserId) : IAuthRequest<AuthUser>;

public sealed class GetCurrentUserValidator : AbstractValidator<GetCurrentUserQuery>
{
    public GetCurrentUserValidator() => RuleFor(query => query.UserId).UserId();
}

public sealed class GetCurrentUserHandler(IAuthAccounts accounts) : IRequestHandler<GetCurrentUserQuery, Result<AuthUser>>
{
    public async Task<Result<AuthUser>> Handle(GetCurrentUserQuery request, CancellationToken cancellationToken)
    {
        var user = await accounts.FindAsync(request.UserId, cancellationToken);
        return user is null ? Result<AuthUser>.Failure(AuthErrors.UserNotFound) : Result<AuthUser>.Success(user);
    }
}
