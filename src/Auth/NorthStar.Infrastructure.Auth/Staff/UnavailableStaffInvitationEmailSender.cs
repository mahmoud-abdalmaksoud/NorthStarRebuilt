using NorthStar.Application.Auth.Staff;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class UnavailableStaffInvitationEmailSender : IStaffInvitationEmailSender
{
    public bool IsConfigured => false;

    public Task SendInvitationAsync(
        string email,
        string displayName,
        string inviteToken,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
