namespace NorthStar.Application.Auth.Abstractions;

public interface IPasswordResetEmailSender
{
    bool IsConfigured { get; }
    Task QueueAsync(PasswordResetMessage message, CancellationToken cancellationToken);
}

public sealed class PasswordResetMessage(string email, string code)
{
    public string Email { get; } = email;
    public string Code { get; } = code;
}
