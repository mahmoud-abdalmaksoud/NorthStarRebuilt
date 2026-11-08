namespace NorthStar.Domain.Products.Common;

/// <summary>
/// Allows a persistence layer to stamp the authenticated actor at save time.
/// Audit stamping does not change domain-managed timestamps.
/// </summary>
public interface IAuditableEntity
{
    DateTime CreatedAt { get; }
    DateTime? UpdatedAt { get; }
    string? CreatedBy { get; }
    string? UpdatedBy { get; }

    /// <summary>
    /// Assigns a nonblank creator id. Repeating the same normalized id is allowed;
    /// replacing an existing creator is rejected.
    /// </summary>
    void SetCreatedBy(string userId);

    /// <summary>
    /// Records the latest nonblank modifier id without changing the creator.
    /// </summary>
    void SetUpdatedBy(string userId);
}
