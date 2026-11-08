using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class Category
{
    private Category()
    {
    }

    private Category(CategoryId id, CategoryName name)
    {
        Id = CategoryId.From(id.Value);
        Name = CategoryName.From(name.Value);
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
    }

    public CategoryId Id { get; private set; }
    public CategoryName Name { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public static Category Create(CategoryId id, CategoryName name) => new(id, name);

    public void ChangeName(CategoryName name)
    {
        Name = CategoryName.From(name.Value);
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
