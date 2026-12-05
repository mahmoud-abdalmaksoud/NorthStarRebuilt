using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class ResetPasswordHandler(IAuthAccounts accounts, ILogger<ResetPasswordHandler>? logger = null)
    : IRequestHandler<ResetPasswordCommand, Result<Unit>>
{
    private readonly ILogger<ResetPasswordHandler> _logger = logger ?? NullLogger<ResetPasswordHandler>.Instance;

    public async Task<Result<Unit>> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var maskedEmail = LogDataMasker.MaskEmail(request.Email);
        var result = await accounts.ResetPasswordAsync(request.Email.Trim(), request.Code, request.NewPassword, cancellationToken);
        if (result.IsSuccess)
        {
            _logger.LogInformation("Password reset completed successfully. MaskedEmail={MaskedEmail}", maskedEmail);
        }
        else
        {
            _logger.LogWarning("Password reset failed. MaskedEmail={MaskedEmail}, ErrorCodes={ErrorCodes}",
                maskedEmail,
                string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
