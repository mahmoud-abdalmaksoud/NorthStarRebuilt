using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class Brand
{
    private Brand()
    {
    }

    private Brand(BrandId id, BrandName name)
    {
        Id = BrandId.From(id.Value);
        Name = BrandName.From(name.Value);
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
    }

    public BrandId Id { get; private set; }
    public BrandName Name { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public static Brand Create(BrandId id, BrandName name) => new(id, name);

    public void ChangeName(BrandName name)
    {
        Name = BrandName.From(name.Value);
        Touch();
    }

    public void Activate()
    {
        IsActive = true;
        Touch();
    }

    public void Deactivate()
    {
        IsActive = false;
        Touch();
    }

    private void Touch() => UpdatedAt = DateTime.UtcNow;
}
