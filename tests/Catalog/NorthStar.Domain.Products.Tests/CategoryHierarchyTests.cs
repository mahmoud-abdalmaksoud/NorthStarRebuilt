using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class CategoryHierarchyTests
{
    [Fact]
    public void Root_category_has_no_parent()
    {
        var category = CreateCategory("Clothing");

        Assert.Null(category.ParentCategory);
        Assert.Null(category.ParentCategoryId);
        Assert.Null(category.UpdatedAt);
    }

    [Fact]
    public void Factory_supports_multiple_levels_without_mutating_ancestors()
    {
        var root = CreateCategory("Clothing");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Men"), root);
        var grandchild = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), child);

        Assert.Same(root, child.ParentCategory);
        Assert.Equal(root.Id, child.ParentCategoryId);
        Assert.Same(child, grandchild.ParentCategory);
        Assert.Equal(child.Id, grandchild.ParentCategoryId);
        Assert.Null(root.UpdatedAt);
        Assert.Null(child.UpdatedAt);
        Assert.Null(grandchild.UpdatedAt);
    }

    [Fact]
    public void Reparenting_preserves_descendant_links_and_only_touches_the_moved_category()
    {
        var originalParent = CreateCategory("Clothing");
        var newParent = CreateCategory("Sale");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Men"), originalParent);
        var grandchild = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), child);

        child.SetParentCategory(newParent);

        Assert.Same(newParent, child.ParentCategory);
        Assert.Equal(newParent.Id, child.ParentCategoryId);
        Assert.Same(child, grandchild.ParentCategory);
        Assert.Equal(child.Id, grandchild.ParentCategoryId);
        Assert.Null(originalParent.UpdatedAt);
        Assert.Null(newParent.UpdatedAt);
        Assert.Null(grandchild.UpdatedAt);
        Assert.NotNull(child.UpdatedAt);
    }

    [Fact]
    public void Assigning_the_same_parent_again_is_a_noop()
    {
        var parent = CreateCategory("Clothing");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), parent);

        child.SetParentCategory(parent);

        Assert.Same(parent, child.ParentCategory);
        Assert.Equal(parent.Id, child.ParentCategoryId);
        Assert.Null(child.UpdatedAt);
        Assert.Null(parent.UpdatedAt);
    }

    [Fact]
    public void Setting_null_parent_makes_category_a_root_and_preserves_descendant_links()
    {
        var parent = CreateCategory("Clothing");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Men"), parent);
        var grandchild = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), child);

        child.SetParentCategory(null);

        Assert.Null(child.ParentCategory);
        Assert.Null(child.ParentCategoryId);
        Assert.Same(child, grandchild.ParentCategory);
        Assert.Equal(child.Id, grandchild.ParentCategoryId);
        Assert.NotNull(child.UpdatedAt);
        Assert.Null(parent.UpdatedAt);
        Assert.Null(grandchild.UpdatedAt);

        var updatedAt = child.UpdatedAt;
        child.SetParentCategory(null);
        Assert.Equal(updatedAt, child.UpdatedAt);
    }

    [Fact]
    public void Setting_null_parent_on_a_root_is_a_noop()
    {
        var root = CreateCategory("Clothing");

        root.SetParentCategory(null);

        Assert.Null(root.ParentCategory);
        Assert.Null(root.ParentCategoryId);
        Assert.Null(root.UpdatedAt);
    }

    [Fact]
    public void Self_parenting_is_rejected_without_mutation()
    {
        var category = CreateCategory("Clothing");

        Assert.Throws<InvalidOperationException>(() => category.SetParentCategory(category));

        Assert.Null(category.ParentCategory);
        Assert.Null(category.ParentCategoryId);
        Assert.Null(category.UpdatedAt);
    }

    [Fact]
    public void Descendant_parenting_is_rejected_without_changing_existing_relationships()
    {
        var root = CreateCategory("Clothing");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Men"), root);
        var grandchild = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), child);

        Assert.Throws<InvalidOperationException>(() => root.SetParentCategory(grandchild));
        Assert.Throws<InvalidOperationException>(() => child.SetParentCategory(grandchild));

        Assert.Null(root.ParentCategory);
        Assert.Null(root.ParentCategoryId);
        Assert.Same(root, child.ParentCategory);
        Assert.Equal(root.Id, child.ParentCategoryId);
        Assert.Same(child, grandchild.ParentCategory);
        Assert.Equal(child.Id, grandchild.ParentCategoryId);
        Assert.Null(root.UpdatedAt);
        Assert.Null(child.UpdatedAt);
        Assert.Null(grandchild.UpdatedAt);
    }

    [Fact]
    public void Cycle_checks_use_identity_even_when_instances_differ()
    {
        var root = CreateCategory("Clothing");
        var child = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), root);
        var sameIdentity = Category.Create(root.Id, CategoryName.From("Another instance"));

        Assert.Throws<InvalidOperationException>(() => sameIdentity.SetParentCategory(child));
        Assert.Throws<InvalidOperationException>(() => Category.Create(root.Id, root.Name, child));

        Assert.Null(sameIdentity.ParentCategory);
        Assert.Null(sameIdentity.ParentCategoryId);
        Assert.Null(sameIdentity.UpdatedAt);
        Assert.Null(root.UpdatedAt);
        Assert.Null(child.UpdatedAt);
    }

    private static Category CreateCategory(string name) => Category.Create(CategoryId.New(), CategoryName.From(name));
}
