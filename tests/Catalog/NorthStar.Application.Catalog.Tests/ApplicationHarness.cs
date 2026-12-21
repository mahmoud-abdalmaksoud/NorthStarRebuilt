using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Tests;

internal sealed class ApplicationHarness : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    internal ApplicationHarness(Product? product = null)
    {
        Store = new FakeStore(product);
        Reader = new FakeReader();
        var services = new ServiceCollection();
        services.AddCatalogApplication();
        services.AddSingleton<IProductWriteRepository>(Store);
        services.AddSingleton<ICatalogUnitOfWork>(Store);
        services.AddSingleton<IProductReadRepository>(Reader);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _scope = _provider.CreateScope();
    }

    internal FakeStore Store { get; }
    internal FakeReader Reader { get; }
    internal ISender Sender => _scope.ServiceProvider.GetRequiredService<ISender>();
    internal ProductCommandExecutor Executor => _scope.ServiceProvider.GetRequiredService<ProductCommandExecutor>();

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    internal static Product Product()
    {
        var product = Domain.Products.Product.Create(ProductId.New(), ProductName.From("Product"),
            ProductDescription.From("Description"), ProductPrice.From(100), ProductSku.From("PRODUCT"));
        product.AddVariant(ProductVariant.Create(ProductVariantId.New(), product.Id, ProductVariantSize.From("Large"),
            ProductVariantColor.From("Blue"), ProductVariantSku.From("VARIANT"), ProductVariantStockQuantity.From(10)));
        return product;
    }
}

internal sealed class FakeStore(Product? product) : IProductWriteRepository, ICatalogUnitOfWork
{
    internal Product? Stored { get; private set; } = product;
    private Product? _tracked;
    private Brand? _newBrand;
    private Category? _newCategory;
    private byte[]? _expected;
    internal long Version { get; set; } = product is null ? 0 : 1;
    internal string Token => Convert.ToBase64String(BitConverter.GetBytes(Version));
    internal int BeginCalls { get; private set; }
    internal int CommitCalls { get; private set; }
    internal int RollbackCalls { get; private set; }
    internal int LoadCalls { get; private set; }
    internal Exception? CommitFailure { get; set; }
    internal HashSet<string> ReservedProductSkus { get; } = [];
    internal HashSet<string> ReservedVariantSkus { get; } = [];
    internal Dictionary<BrandId, Brand> Brands { get; } = [];
    internal Dictionary<CategoryId, Category> Categories { get; } = [];

    public Task<Product?> GetForUpdateAsync(ProductId id, bool includeDeleted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LoadCalls++;
        _tracked = Stored is not null && Stored.Id == id && (includeDeleted || !Stored.IsDeleted) ? Clone(Stored) : null;
        return Task.FromResult(_tracked);
    }

    public void Add(Product value) => _tracked = value;
    public void Add(Brand value) => _newBrand = value;
    public void Add(Category value) => _newCategory = value;
    public byte[] GetVersion(Product value) => BitConverter.GetBytes(Version);
    public void SetExpectedVersion(Product value, byte[] version) => _expected = version;

    public Task<bool> ProductSkuExistsAsync(ProductSku sku, ProductId? exceptId, CancellationToken cancellationToken) =>
        Task.FromResult(ReservedProductSkus.Contains(sku.Value) || Stored is not null && Stored.Id != exceptId && Stored.SKU == sku);

    public Task<bool> VariantSkuExistsAsync(ProductVariantSku sku, ProductVariantId? exceptId, CancellationToken cancellationToken) =>
        Task.FromResult(ReservedVariantSkus.Contains(sku.Value) ||
            Stored?.Variants.Any(variant => variant.Id != exceptId && variant.VariantSKU == sku) == true);

    public Task<Brand?> FindBrandAsync(BrandId id, CancellationToken cancellationToken) =>
        Task.FromResult(Brands.GetValueOrDefault(id));

    public Task<Category?> FindCategoryAsync(CategoryId id, CancellationToken cancellationToken) =>
        Task.FromResult(Categories.GetValueOrDefault(id));

    public Task BeginAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginCalls++;
        _tracked = null;
        _newBrand = null;
        _newCategory = null;
        _expected = null;
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommitCalls++;
        if (CommitFailure is not null) throw CommitFailure;
        if (_expected is not null && !_expected.SequenceEqual(BitConverter.GetBytes(Version)))
            throw new CatalogWriteConflictException("catalog.concurrency", "Changed concurrently.");
        if (_tracked is not null)
        {
            Stored = _tracked;
            Version++;
        }
        else if (_newBrand is not null) Brands.Add(_newBrand.Id, _newBrand);
        else if (_newCategory is not null) Categories.Add(_newCategory.Id, _newCategory);
        else throw new InvalidOperationException("No tracked catalog changes.");
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        RollbackCalls++;
        _tracked = null;
        _newBrand = null;
        _newCategory = null;
        _expected = null;
        return Task.CompletedTask;
    }

    private static Product Clone(Product source)
    {
        var clone = Domain.Products.Product.Create(source.Id, source.Name, source.Description, source.BasePrice, source.SKU);
        clone.SetDiscountPrice(source.DiscountPrice);
        clone.SetFeatured(source.IsFeatured);
        clone.AssignBrand(source.Brand);
        clone.AssignCategory(source.Category);
        foreach (var image in source.Images)
            clone.AddImage(ProductImage.Create(image.Id, clone.Id, image.ImageUrl, image.SortOrder), image.IsMain);
        foreach (var variant in source.Variants)
        {
            clone.AddVariant(ProductVariant.Create(variant.Id, clone.Id, variant.Size, variant.Color,
                variant.VariantSKU, variant.StockQuantity, variant.PriceOverride));
            clone.SetVariantActive(variant.Id, variant.IsActive);
            foreach (var image in variant.VariantImages) clone.AddVariantImage(variant.Id, image.Id);
        }
        foreach (var review in source.Reviews)
            clone.AddReview(ProductReview.Create(review.Id, clone.Id, review.UserId, review.RatingValue, review.Comment));
        if (!source.IsActive) clone.Deactivate();
        if (source.IsDeleted) clone.SoftDelete();
        return clone;
    }
}

internal sealed class FakeReader : IProductReadRepository
{
    internal int ListCalls { get; private set; }
    internal ProductReadScope? LastScope { get; private set; }

    public Task<PagedResult<ProductSummaryDto>> ListAsync(ProductSearch search, ProductReadScope scope, bool? isActive, CancellationToken cancellationToken)
    {
        ListCalls++;
        LastScope = scope;
        return Task.FromResult(new PagedResult<ProductSummaryDto>([], search.Page, search.PageSize, 0));
    }
    public Task<ProductDetailsDto?> GetAsync(Guid id, ProductReadScope scope, CancellationToken cancellationToken)
    {
        LastScope = scope;
        return Task.FromResult<ProductDetailsDto?>(null);
    }
    public Task<ProductReviewsDto?> GetReviewsAsync(Guid productId, int page, int pageSize, ProductReadScope scope, CancellationToken cancellationToken) =>
        Task.FromResult<ProductReviewsDto?>(null);
    public Task<IReadOnlyList<BrandLookupDto>> ListBrandsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BrandLookupDto>>([]);
    public Task<IReadOnlyList<CategoryLookupDto>> ListCategoriesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CategoryLookupDto>>([]);
}
