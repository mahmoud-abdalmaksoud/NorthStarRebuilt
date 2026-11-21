using FluentValidation;
using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record ForgotPasswordCommand(string Email) : IAuthRequest<Unit>;

public sealed class ForgotPasswordValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordValidator() => RuleFor(command => command.Email).Email();
}

public sealed class ForgotPasswordHandler(IAuthAccounts accounts, IPasswordResetEmailSender emailSender)
    : IRequestHandler<ForgotPasswordCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(ForgotPasswordCommand request, CancellationToken cancellationToken)
    {
        if (!emailSender.IsConfigured) return Result<Unit>.Failure(AuthErrors.PasswordResetUnavailable);

        var message = await accounts.CreatePasswordResetAsync(request.Email.Trim(), cancellationToken);
        if (message is not null) await emailSender.QueueAsync(message, cancellationToken);
        return Result<Unit>.Success(Unit.Value);
    }
}
