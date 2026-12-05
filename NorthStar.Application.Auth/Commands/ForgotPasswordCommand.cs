using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record ForgotPasswordCommand(string Email) : IAuthRequest<Unit>;

public sealed class ForgotPasswordValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordValidator() => RuleFor(command => command.Email).Email();
}

public sealed class ForgotPasswordHandler(
    IAuthAccounts accounts,
    IPasswordResetEmailSender emailSender,
    ILogger<ForgotPasswordHandler>? logger = null)
    : IRequestHandler<ForgotPasswordCommand, Result<Unit>>
{
    private readonly ILogger<ForgotPasswordHandler> _logger = logger ?? NullLogger<ForgotPasswordHandler>.Instance;

    public async Task<Result<Unit>> Handle(ForgotPasswordCommand request, CancellationToken cancellationToken)
    {
        var maskedEmail = LogDataMasker.MaskEmail(request.Email);
        if (!emailSender.IsConfigured)
        {
            _logger.LogWarning("Password reset request rejected because email sender is not configured. MaskedEmail={MaskedEmail}", maskedEmail);
            return Result<Unit>.Failure(AuthErrors.PasswordResetUnavailable);
        }

        var message = await accounts.CreatePasswordResetAsync(request.Email.Trim(), cancellationToken);
        if (message is not null)
        {
            await emailSender.QueueAsync(message, cancellationToken);
            _logger.LogInformation("Password reset email queued. MaskedEmail={MaskedEmail}", maskedEmail);
        }
        else
        {
            _logger.LogDebug("Password reset requested for unrecognized or ineligible account. MaskedEmail={MaskedEmail}", maskedEmail);
        }

        return Result<Unit>.Success(Unit.Value);
    }
}
