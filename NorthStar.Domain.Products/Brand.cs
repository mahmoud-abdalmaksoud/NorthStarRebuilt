using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class Brand : Entity<BrandId>
{
    private Brand()
    {
    }

    private Brand(BrandId id, BrandName name)
        : base(BrandId.From(id.Value))
    {
        Name = BrandName.From(name.Value);
        IsActive = true;
    }

    public BrandName Name { get; private set; }
    public bool IsActive { get; private set; }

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
}
