using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record RegisterUserCommand(string Email, string Password) : IAuthRequest<AuthUser>;

public sealed class RegisterUserValidator : AbstractValidator<RegisterUserCommand>
{
    public RegisterUserValidator()
    {
        RuleFor(command => command.Email).Email();
        RuleFor(command => command.Password).NewPassword();
    }
}

public sealed class RegisterUserHandler(IAuthAccounts accounts) : IRequestHandler<RegisterUserCommand, Result<AuthUser>>
{
    public Task<Result<AuthUser>> Handle(RegisterUserCommand request, CancellationToken cancellationToken) =>
        accounts.RegisterAsync(request.Email.Trim(), request.Password, cancellationToken);
}
