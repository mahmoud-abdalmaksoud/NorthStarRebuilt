using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record ChangePasswordCommand(string UserId, string CurrentPassword, string NewPassword) : IAuthRequest<Unit>;

public sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator()
    {
        RuleFor(command => command.UserId).UserId();
        RuleFor(command => command.CurrentPassword).NotEmpty();
        RuleFor(command => command.NewPassword).NewPassword();
    }
}

public sealed class ChangePasswordHandler(IAuthAccounts accounts) : IRequestHandler<ChangePasswordCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken) =>
        accounts.ChangePasswordAsync(request.UserId, request.CurrentPassword, request.NewPassword, cancellationToken);
}
