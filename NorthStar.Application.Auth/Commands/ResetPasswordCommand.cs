using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record ResetPasswordCommand(string Email, string Code, string NewPassword) : IAuthRequest<Unit>;

public sealed class ResetPasswordValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordValidator()
    {
        RuleFor(command => command.Email).Email();
        RuleFor(command => command.Code).NotEmpty().MaximumLength(4096);
        RuleFor(command => command.NewPassword).NewPassword();
    }
}

public sealed class ResetPasswordHandler(IAuthAccounts accounts) : IRequestHandler<ResetPasswordCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(ResetPasswordCommand request, CancellationToken cancellationToken) =>
        accounts.ResetPasswordAsync(request.Email.Trim(), request.Code, request.NewPassword, cancellationToken);
}
