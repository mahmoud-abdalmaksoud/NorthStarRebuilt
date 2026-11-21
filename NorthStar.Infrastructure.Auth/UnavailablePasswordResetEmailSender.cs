using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Infrastructure.Auth;

internal sealed class UnavailablePasswordResetEmailSender : IPasswordResetEmailSender
{
    public bool IsConfigured => false;

    public Task QueueAsync(PasswordResetMessage message, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Password reset email delivery has not been configured.");
}
