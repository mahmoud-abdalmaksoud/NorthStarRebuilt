namespace NorthStar.Application.Auth.Abstractions;

public interface IExternalOAuthProvider
{
    string Name { get; }
    Task<Result<ExternalIdentity>> VerifyAsync(string code, string origin, CancellationToken cancellationToken);
}

public sealed record ExternalIdentity(string Subject, string Email);
