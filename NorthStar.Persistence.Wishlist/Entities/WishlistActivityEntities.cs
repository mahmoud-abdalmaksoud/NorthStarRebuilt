namespace NorthStar.Persistence.Wishlist.Entities;

/// <summary>
/// Privacy-preserving aggregate wishlist activity event. Intentionally stores ZERO customer identifiers.
/// </summary>
public sealed class WishlistActivityEvent
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string EventType { get; set; } = string.Empty; // Added | Removed
    public DateTime OccurredAtUtc { get; set; }
    public DateOnly LocalBusinessDate { get; set; }
}

public sealed class WishlistCoverageMetadata
{
    public int Id { get; set; }
    public DateTime ActivityTrackingStartedAtUtc { get; set; }
}
