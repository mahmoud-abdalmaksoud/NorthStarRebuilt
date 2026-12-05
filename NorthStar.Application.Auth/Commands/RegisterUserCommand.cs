using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class RegisterUserHandler(IAuthAccounts accounts, ILogger<RegisterUserHandler>? logger = null)
    : IRequestHandler<RegisterUserCommand, Result<AuthUser>>
{
    private readonly ILogger<RegisterUserHandler> _logger = logger ?? NullLogger<RegisterUserHandler>.Instance;

    public async Task<Result<AuthUser>> Handle(RegisterUserCommand request, CancellationToken cancellationToken)
    {
        var result = await accounts.RegisterAsync(request.Email.Trim(), request.Password, cancellationToken);
        if (result.IsSuccess)
        {
            _logger.LogInformation("User account registered. TargetUserId={TargetUserId}", result.Value.Id);
        }
        else
        {
            _logger.LogWarning("User registration failed. MaskedEmail={MaskedEmail}, ErrorCodes={ErrorCodes}",
                LogDataMasker.MaskEmail(request.Email),
                string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
