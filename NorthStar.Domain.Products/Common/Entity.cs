namespace NorthStar.Domain.Products.Common;

/// <summary>
/// Shared identity, UTC timestamps, and save-time user auditing for domain entities.
/// </summary>
public abstract class Entity<TId> : IAuditableEntity where TId : notnull
{
    protected Entity()
    {
    }

    protected Entity(TId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (EqualityComparer<TId>.Default.Equals(id, default!))
        {
            throw new ArgumentOutOfRangeException(nameof(id), id, "An entity id cannot be the default value.");
        }

        Id = id;
        CreatedAt = DateTime.UtcNow;
    }

    public TId Id { get; private set; } = default!;
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public string? CreatedBy { get; private set; }
    public string? UpdatedBy { get; private set; }

    void IAuditableEntity.SetCreatedBy(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var normalized = userId.Trim();
        if (CreatedBy is not null && !string.Equals(CreatedBy, normalized, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The entity's creator cannot be changed once assigned.");
        }

        CreatedBy = normalized;
    }

    void IAuditableEntity.SetUpdatedBy(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        UpdatedBy = userId.Trim();
    }

    
    protected void Touch() => UpdatedAt = DateTime.UtcNow;
}
