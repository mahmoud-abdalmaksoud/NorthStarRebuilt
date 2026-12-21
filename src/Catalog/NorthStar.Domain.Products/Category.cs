using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class Category : Entity<CategoryId>
{
    private Category()
    {
    }

    private Category(
        CategoryId id,
        CategoryName name,
        Category? parentCategory,
        ProductImageUrl? imageUrl,
        bool isVisible)
        : base(CategoryId.From(id.Value))
    {
        Name = CategoryName.From(name.Value);
        ValidateParent(parentCategory);
        ParentCategory = parentCategory;
        ParentCategoryId = parentCategory?.Id;
        ImageUrl = imageUrl;
        IsVisible = isVisible;
        IsArchived = false;
        IsActive = true;
    }

    public CategoryName Name { get; private set; }
    public CategoryId? ParentCategoryId { get; private set; }
    public Category? ParentCategory { get; private set; }
    public ProductImageUrl? ImageUrl { get; private set; }
    public bool IsVisible { get; private set; } = true;
    public bool IsArchived { get; private set; }
    public DateTime? ArchivedAt { get; private set; }
    public bool IsActive { get; private set; }

    public static Category Create(
        CategoryId id,
        CategoryName name,
        Category? parentCategory = null,
        ProductImageUrl? imageUrl = null,
        bool isVisible = true) =>
        new(id, name, parentCategory, imageUrl, isVisible);

    public void SetParentCategory(Category? parentCategory)
    {
        if (IsArchived)
            throw new InvalidOperationException("Cannot reparent an archived category. Restore it first.");

        if (parentCategory is not null && parentCategory.IsArchived)
            throw new InvalidOperationException("Cannot place a category under an archived parent category.");

        if (ReferenceEquals(ParentCategory, parentCategory) && ParentCategoryId == parentCategory?.Id) return;

        ValidateParent(parentCategory);
        ParentCategory = parentCategory;
        ParentCategoryId = parentCategory?.Id;
        Touch();
    }

    public void ChangeName(CategoryName name)
    {
        if (IsArchived)
            throw new InvalidOperationException("Cannot rename an archived category. Restore it first.");

        Name = CategoryName.From(name.Value);
        Touch();
    }

    public void SetImageUrl(ProductImageUrl? imageUrl)
    {
        if (IsArchived)
            throw new InvalidOperationException("Cannot modify images on an archived category.");

        ImageUrl = imageUrl;
        Touch();
    }

    public void SetVisibility(bool isVisible)
    {
        if (IsArchived && isVisible)
            throw new InvalidOperationException("Cannot show an archived category in storefront navigation.");

        IsVisible = isVisible;
        Touch();
    }

    public void Archive(DateTime utcNow)
    {
        if (IsArchived) return;
        IsArchived = true;
        IsActive = false;
        IsVisible = false;
        ArchivedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        Touch();
    }

    public void Restore(Category? newParent = null, bool clearParent = false)
    {
        if (!IsArchived)
            throw new InvalidOperationException("Category is not archived.");

        if (newParent is not null)
        {
            if (newParent.IsArchived)
                throw new InvalidOperationException("Cannot restore a category under an archived parent category.");
            ValidateParent(newParent);
            ParentCategory = newParent;
            ParentCategoryId = newParent.Id;
        }
        else if (clearParent)
        {
            ParentCategory = null;
            ParentCategoryId = null;
        }
        else if (ParentCategory is not null && ParentCategory.IsArchived)
        {
            throw new InvalidOperationException("Parent category is archived. Choose an active parent or restore as a root category.");
        }

        IsArchived = false;
        IsActive = true;
        // Restored hidden so staff deliberately review before exposing in storefront navigation.
        IsVisible = false;
        ArchivedAt = null;
        Touch();
    }

    public void Activate()
    {
        IsActive = true;
        IsArchived = false;
        ArchivedAt = null;
        Touch();
    }

    public void Deactivate()
    {
        IsActive = false;
        IsVisible = false;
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
}
