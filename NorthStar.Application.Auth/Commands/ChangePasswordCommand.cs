using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth.Commands;

public sealed record ChangePasswordCommand(string UserId, string CurrentPassword, string NewPassword) : IAuthRequest<Unit>;

public sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator()
    {
        RuleFor(command => command.UserId).UserId();
        RuleFor(command => command.CurrentPassword).NotEmpty().MaximumLength(128);
        RuleFor(command => command.NewPassword).NewPassword();
    }
}

public sealed class ChangePasswordHandler(IAuthAccounts accounts, ILogger<ChangePasswordHandler>? logger = null)
    : IRequestHandler<ChangePasswordCommand, Result<Unit>>
{
    private readonly ILogger<ChangePasswordHandler> _logger = logger ?? NullLogger<ChangePasswordHandler>.Instance;

    public async Task<Result<Unit>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        var result = await accounts.ChangePasswordAsync(request.UserId, request.CurrentPassword, request.NewPassword, cancellationToken);
        if (result.IsSuccess)
        {
            _logger.LogInformation("User password changed successfully. SubjectId={SubjectId}", request.UserId);
        }
        else
        {
            _logger.LogWarning("User password change failed. SubjectId={SubjectId}, ErrorCodes={ErrorCodes}",
                request.UserId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
