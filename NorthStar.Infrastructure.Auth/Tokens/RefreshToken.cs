namespace NorthStar.Infrastructure.Auth.Tokens;

internal sealed class RefreshToken
{
    public required byte[] Hash { get; init; }
    public required Guid FamilyId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? RotatedAt { get; set; }
}

internal sealed class RefreshTokenFamily
{
    public Guid Id { get; init; }
    public required string UserId { get; init; }
    public required byte[] SecurityStampHash { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; set; }
}
