using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class CatalogBusinessRulesAndSecurityTests
{
    [Theory]
    [InlineData("https://cdn.example.com/images/jacket.jpg")]
    [InlineData("http://images.example.org/p/1.png")]
    [InlineData("https://172.15.0.1/img.jpg")]
    [InlineData("https://172.32.0.1/img.jpg")]
    [InlineData("https://100.63.0.1/img.jpg")]
    [InlineData("https://100.128.0.1/img.jpg")]
    public void ProductImageUrl_accepts_public_http_and_https_urls(string url)
    {
        var vo = ProductImageUrl.From($"  {url}  ");
        Assert.Equal(url, vo.Value);
        Assert.Equal(url, vo.ToString());
    }

    [Theory]
    [InlineData("ftp://cdn.example.com/img.jpg")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/relative/path.jpg")]
    [InlineData("http://localhost/img.jpg")]
    [InlineData("https://api.localhost/img.jpg")]
    [InlineData("https://metadata.internal/img.jpg")]
    [InlineData("http://127.0.0.1/img.jpg")]
    [InlineData("http://0.0.0.0/img.jpg")]
    [InlineData("http://10.0.0.5/img.jpg")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://172.16.0.1/img.jpg")]
    [InlineData("http://172.31.255.254/img.jpg")]
    [InlineData("http://192.168.1.10/img.jpg")]
    [InlineData("http://100.64.0.1/img.jpg")]
    [InlineData("http://100.127.255.254/img.jpg")]
    [InlineData("http://[::1]/img.jpg")]
    [InlineData("http://[::]/img.jpg")]
    [InlineData("http://[::ffff:169.254.169.254]/img.jpg")]
    [InlineData("http://[fe80::1]/img.jpg")]
    [InlineData("http://[fc00::1]/img.jpg")]
    [InlineData("http://[fd12:3456::1]/img.jpg")]
    [InlineData("https://user:pass@cdn.example.com/img.jpg")]
    [InlineData("https://printer.local/img.jpg")]
    [InlineData("https://1.0.0.127.in-addr.arpa/img.jpg")]
    [InlineData("http://elasticsearch:9200/img.jpg")]
    [InlineData("http://localhost./img.jpg")]
    public void ProductImageUrl_rejects_non_http_and_internal_ssrf_targets(string unsafeUrl) =>
        Assert.Throws<ArgumentException>(() => ProductImageUrl.From(unsafeUrl));

    [Fact]
    public void ProductImageUrl_rejects_urls_exceeding_max_length()
    {
        var tooLong = "https://cdn.example.com/" + new string('a', ProductImageUrl.MaxLength);
        Assert.Throws<ArgumentException>(() => ProductImageUrl.From(tooLong));
    }

    [Fact]
    public void Review_and_average_rating_value_objects_enforce_bounds_rounding_and_normalization()
    {
        Assert.Equal(0m, ProductAverageRating.Zero.Value);
        Assert.Equal(4.26m, ProductAverageRating.From(4.255m).Value); // MidpointRounding.ToEven
        Assert.Equal("4.26", ProductAverageRating.From(4.255m).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductAverageRating.From(-0.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductAverageRating.From(5.01m));

        Assert.Equal(1, ProductReviewRating.From(1).Value);
        Assert.Equal("5", ProductReviewRating.From(5).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReviewRating.From(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReviewRating.From(6));

        Assert.Equal(string.Empty, ProductReviewComment.From(null).Value);
        Assert.Equal("Great fit", ProductReviewComment.From("  Great fit  ").ToString());
        Assert.Equal(ProductReviewComment.MaxLength, ProductReviewComment.From(new string('x', ProductReviewComment.MaxLength)).Value.Length);
        Assert.Throws<ArgumentException>(() => ProductReviewComment.From(new string('x', ProductReviewComment.MaxLength + 1)));
    }

    [Fact]
    public void Category_archive_restore_and_mutation_invariants_are_enforced()
    {
        var root = Category.Create(CategoryId.New(), CategoryName.From("Apparel"));
        var child = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), parentCategory: root);
        var altParent = Category.Create(CategoryId.New(), CategoryName.From("Outerwear"));
        var archivedAt = new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc);

        // Cannot restore an unarchived category
        Assert.Throws<InvalidOperationException>(() => child.Restore());

        child.Archive(archivedAt);
        Assert.True(child.IsArchived);
        Assert.False(child.IsActive);
        Assert.False(child.IsVisible);
        Assert.Equal(archivedAt, child.ArchivedAt);

        // Idempotent second archive preserves state
        child.Archive(archivedAt.AddHours(1));
        Assert.Equal(archivedAt, child.ArchivedAt);

        // Mutations blocked while archived
        Assert.Throws<InvalidOperationException>(() => child.ChangeName(CategoryName.From("Coats")));
        Assert.Throws<InvalidOperationException>(() => child.SetImageUrl(ProductImageUrl.From("https://cdn.example.com/a.jpg")));
        Assert.Throws<InvalidOperationException>(() => child.SetParentCategory(altParent));
        Assert.Throws<InvalidOperationException>(() => child.SetVisibility(true));

        // Active category cannot be reparented under an archived parent
        Assert.Throws<InvalidOperationException>(() => altParent.SetParentCategory(child));

        // Archive root -> child cannot restore under archived root without clearParent or active newParent
        root.Archive(archivedAt);
        Assert.Throws<InvalidOperationException>(() => child.Restore());
        Assert.Throws<InvalidOperationException>(() => child.Restore(newParent: root));

        // Restore under active parent -> hidden by default until staff review
        child.Restore(newParent: altParent);
        Assert.False(child.IsArchived);
        Assert.True(child.IsActive);
        Assert.False(child.IsVisible);
        Assert.Null(child.ArchivedAt);
        Assert.Equal(altParent.Id, child.ParentCategoryId);

        // Archive again and restore as root via clearParent
        child.Archive(archivedAt);
        child.Restore(clearParent: true);
        Assert.Null(child.ParentCategoryId);
        Assert.Null(child.ParentCategory);

        // Deactivate & Activate transitions
        child.SetVisibility(true);
        child.Deactivate();
        Assert.False(child.IsActive);
        Assert.False(child.IsVisible);

        child.Activate();
        Assert.True(child.IsActive);
        Assert.False(child.IsArchived);
    }
}
