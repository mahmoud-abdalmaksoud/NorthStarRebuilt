using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class Category
{
    private Category()
    {
    }

    private Category(CategoryId id, CategoryName name, Category? parentCategory)
    {
        Id = CategoryId.From(id.Value);
        Name = CategoryName.From(name.Value);
        ValidateParent(parentCategory);
        ParentCategory = parentCategory;
        ParentCategoryId = parentCategory?.Id;
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
    }

    public CategoryId Id { get; private set; }
    public CategoryName Name { get; private set; }
    public CategoryId? ParentCategoryId { get; private set; }
    public Category? ParentCategory { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public static Category Create(CategoryId id, CategoryName name, Category? parentCategory = null) =>
        new(id, name, parentCategory);

    public void SetParentCategory(Category? parentCategory)
    {
        if (ReferenceEquals(ParentCategory, parentCategory) && ParentCategoryId == parentCategory?.Id) return;

        ValidateParent(parentCategory);
        ParentCategory = parentCategory;
        ParentCategoryId = parentCategory?.Id;
        Touch();
    }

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

    private void ValidateParent(Category? parentCategory)
    {
        var visitedIds = new HashSet<CategoryId>();
        for (var ancestor = parentCategory; ancestor is not null; ancestor = ancestor.ParentCategory)
        {
            if (ancestor.Id == Id)
            {
                throw new InvalidOperationException("A category cannot be its own parent or be placed beneath one of its descendants.");
            }

            if (!visitedIds.Add(ancestor.Id))
            {
                throw new InvalidOperationException("The parent category hierarchy contains a cycle.");
            }

            if (ancestor.ParentCategoryId.HasValue && ancestor.ParentCategory is null)
            {
                throw new InvalidOperationException("Load the complete parent category hierarchy before changing category relationships.");
            }
        }
    }

    private void Touch() => UpdatedAt = DateTime.UtcNow;
}
