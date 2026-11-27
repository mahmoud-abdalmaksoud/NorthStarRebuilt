using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

public sealed class ApplicationPersistenceTests
{
    [SqlServerFact]
    public async Task Detail_and_review_reads_preserve_utc_paging_and_missing_product_behavior()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        product.Activate();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IProductReadRepository>();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var id = product.Id.Value;

        var details = await reader.GetAsync(id, ProductReadScope.Browse, CancellationToken.None);
        Assert.NotNull(details);
        Assert.Equal("North Star", details.BrandName);
        Assert.Equal("Jackets", details.CategoryName);
        Assert.Equal(DateTimeKind.Utc, details.CreatedAt.Kind);
        Assert.NotNull(details.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, details.UpdatedAt.Value.Kind);
        Assert.Null(details.DeletedAt);
        Assert.Equal(2, details.ReviewCount);

        // Equal timestamps exercise the Id tiebreaker across page boundaries.
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE ProductReviews SET CreatedAt = {product.CreatedAt} WHERE ProductId = {id}");
        var first = await reader.GetReviewsAsync(id, 1, 1, ProductReadScope.Browse, CancellationToken.None);
        var second = await reader.GetReviewsAsync(id, 2, 1, ProductReadScope.Admin, CancellationToken.None);
        var beyond = await reader.GetReviewsAsync(id, 3, 1, ProductReadScope.Browse, CancellationToken.None);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(beyond);
        Assert.Equal(details.Version, first.Version);
        Assert.Equal(2, first.Reviews.TotalCount);
        var firstReview = Assert.Single(first.Reviews.Items);
        var secondReview = Assert.Single(second.Reviews.Items);
        Assert.NotEqual(firstReview.Id, secondReview.Id);
        Assert.Equal(DateTimeKind.Utc, firstReview.CreatedAt.Kind);
        Assert.Null(firstReview.UserId);
        Assert.NotNull(secondReview.UserId);
        Assert.Empty(beyond.Reviews.Items);
        Assert.Equal(2, beyond.Reviews.TotalCount);

        var missing = Guid.NewGuid();
        foreach (var readScope in Enum.GetValues<ProductReadScope>())
        {
            Assert.Null(await reader.GetAsync(missing, readScope, CancellationToken.None));
            Assert.Null(await reader.GetReviewsAsync(missing, 1, 10, readScope, CancellationToken.None));
        }
        Assert.Null(await reader.GetAsync(id, ProductReadScope.Deleted, CancellationToken.None));
        Assert.Null(await reader.GetReviewsAsync(id, 1, 10, ProductReadScope.Deleted, CancellationToken.None));
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
    }

    [SqlServerFact]
    public async Task Lookup_reads_filter_inactive_rows_sort_ties_and_preserve_parent_ids()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var brands = new[]
        {
            Brand.Create(BrandId.New(), BrandName.From("Same")),
            Brand.Create(BrandId.New(), BrandName.From("Same")),
            Brand.Create(BrandId.New(), BrandName.From("Hidden"))
        };
        brands[2].Deactivate();
        var parent = Category.Create(CategoryId.New(), CategoryName.From("Same"));
        var child = Category.Create(CategoryId.New(), CategoryName.From("Same"), parent);
        var hidden = Category.Create(CategoryId.New(), CategoryName.From("Hidden"));
        hidden.Deactivate();
        await using (var context = database.CreateContext())
        {
            context.AddRange(brands);
            context.AddRange(parent, child, hidden);
            await context.SaveChangesAsync();
        }

        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IProductReadRepository>();
        var brandRows = await reader.ListBrandsAsync(CancellationToken.None);
        var categoryRows = await reader.ListCategoriesAsync(CancellationToken.None);
        // Use SQL Server's uniqueidentifier ordering rather than Guid.CompareTo.
        Assert.Equal(brands.Take(2).Select(brand => brand.Id.Value)
            .OrderBy(id => new System.Data.SqlTypes.SqlGuid(id)), brandRows.Select(row => row.Id));
        Assert.Equal(new[] { parent.Id.Value, child.Id.Value }
            .OrderBy(id => new System.Data.SqlTypes.SqlGuid(id)), categoryRows.Select(row => row.Id));
        Assert.Null(categoryRows.Single(row => row.Id == parent.Id.Value).ParentCategoryId);
        Assert.Equal(parent.Id.Value, categoryRows.Single(row => row.Id == child.Id.Value).ParentCategoryId);
    }

    [SqlServerFact]
    public async Task Repositories_share_the_catalog_context_transaction_for_reads_commit_and_rollback()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<IProductWriteRepository>();
        var reader = scope.ServiceProvider.GetRequiredService<IProductReadRepository>();
        var unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
        var product = CatalogTestData.CreateProduct("TRANSACTION-ROLLBACK");

        await unit.BeginAsync(CancellationToken.None);
        writer.Add(product);
        // Flush within the unit's transaction without committing it. The read
        // repository must use this same context/transaction to see the row.
        await context.SaveChangesAsync();
        var visible = await reader.GetAsync(product.Id.Value, ProductReadScope.Browse, CancellationToken.None);
        Assert.NotNull(visible);
        Assert.Equal(product.Id.Value, visible.Id);
        Assert.Single(context.ChangeTracker.Entries()); // Dapper reads add no tracked entities.

        await unit.RollbackAsync(CancellationToken.None);
        Assert.Null(await reader.GetAsync(product.Id.Value, ProductReadScope.Browse, CancellationToken.None));
        Assert.Empty(context.ChangeTracker.Entries());

        var committed = CatalogTestData.CreateProduct("TRANSACTION-COMMIT");
        await unit.BeginAsync(CancellationToken.None);
        writer.Add(committed);
        await unit.CommitAsync(CancellationToken.None);
        Assert.NotNull(await reader.GetAsync(committed.Id.Value, ProductReadScope.Browse, CancellationToken.None));

        await using var independent = database.CreateContext();
        Assert.False(await independent.Products.AnyAsync(item => item.Id == product.Id));
        Assert.True(await independent.Products.AnyAsync(item => item.Id == committed.Id));
    }

    [SqlServerFact]
    public async Task Product_variant_image_and_inventory_commands_work_through_mediatr()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var created = Success(await sender.Send(new CreateProduct(" Jacket ", null, " jacket ", 100, 80)));
        var id = created.ProductId;
        var version = created.Version;
        Assert.Equal(8, Convert.FromBase64String(version).Length);

        var addedVariant = Success(await sender.Send(new AddVariant(id, version, "Large", "Blue", "JACKET-L", 10, 110)));
        var variantId = addedVariant.ResourceId!.Value;
        version = addedVariant.Version;
        version = Success(await sender.Send(new UpdateVariant(id, version, variantId, "XL", "Red", "JACKET-XL", 120))).Version;
        version = Success(await sender.Send(new RestockVariant(id, version, variantId, 5))).Version;
        version = Success(await sender.Send(new ReduceVariantStock(id, version, variantId, 3))).Version;

        var image = Success(await sender.Send(new AddProductImage(id, version, "https://example.com/one.jpg")));
        var imageId = image.ResourceId!.Value;
        version = image.Version;
        var otherImage = Success(await sender.Send(new AddProductImage(id, version, "https://example.com/two.jpg", 2)));
        version = otherImage.Version;
        version = Success(await sender.Send(new AssignVariantImage(id, version, variantId, imageId))).Version;
        var duplicate = await sender.Send(new AssignVariantImage(id, version, variantId, imageId));
        Assert.Equal("catalog.image_already_assigned", Assert.Single(duplicate.Errors).Code);
        version = Success(await sender.Send(new UpdateProductImage(id, version, imageId, "https://example.com/updated.jpg", 3))).Version;
        version = Success(await sender.Send(new SetPrimaryProductImage(id, version, otherImage.ResourceId!.Value))).Version;
        version = Success(await sender.Send(new SetVariantActive(id, version, variantId, false))).Version;

        var normal = Success(await sender.Send(new GetProduct(id)));
        Assert.Empty(normal.Variants);
        var admin = Success(await sender.Send(new GetAdminProduct(id)));
        var variant = Assert.Single(admin.Variants);
        Assert.Equal("XL", variant.Size);
        Assert.Equal("Red", variant.Color);
        Assert.Equal(12, variant.StockQuantity);
        Assert.Equal(120m, variant.PriceOverride);
        Assert.Equal(imageId, Assert.Single(variant.ImageIds));
        Assert.Equal("https://example.com/updated.jpg", admin.Images.Single(item => item.Id == imageId).ImageUrl);

        version = Success(await sender.Send(new SetVariantActive(id, version, variantId, true))).Version;
        version = Success(await sender.Send(new RemoveVariantImage(id, version, variantId, imageId))).Version;
        version = Success(await sender.Send(new RemoveProductImage(id, version, imageId))).Version;
        version = Success(await sender.Send(new RemoveVariant(id, version, variantId))).Version;
        version = Success(await sender.Send(new UpdateProduct(id, version, "Updated", "Description", "JACKET-NEW",
            50, 40, true, null, null))).Version;

        var updated = Success(await sender.Send(new GetProduct(id)));
        Assert.Equal("Updated", updated.Name);
        Assert.Equal(50m, updated.BasePrice);
        Assert.Equal(40m, updated.DiscountPrice);
        Assert.Empty(updated.Variants);
        Assert.Single(updated.Images);
        Assert.True(updated.Images[0].IsMain);
        Assert.Equal(version, updated.Version);
        await using var inspect = database.CreateContext();
        var stored = await inspect.Products.SingleAsync();
        Assert.Null(stored.CreatedBy);
        Assert.Null(stored.UpdatedBy);
    }

    [SqlServerFact]
    public async Task Soft_delete_filters_every_direct_set_and_restore_preserves_children_but_stays_inactive()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        product.Activate();
        product.SetVariantActive(product.Variants.First().Id, false);
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var id = product.Id.Value;

        var details = Success(await sender.Send(new GetProduct(id)));
        Assert.Single(details.Variants);
        Assert.Equal(2, Success(await sender.Send(new GetAdminProduct(id))).Variants.Count);
        Assert.All(Success(await sender.Send(new ListProductReviews(id))).Reviews.Items, review => Assert.Null(review.UserId));
        Assert.All(Success(await sender.Send(new ListAdminProductReviews(id))).Reviews.Items, review => Assert.NotNull(review.UserId));

        var deleted = Success(await sender.Send(new SoftDeleteProduct(id, details.Version)));
        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new GetProduct(id))).Errors).Kind);
        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new GetAdminProduct(id))).Errors).Kind);
        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new ListProductReviews(id))).Errors).Kind);
        Assert.Equal(0, Success(await sender.Send(new ListAdminProducts(new()))).TotalCount);
        Assert.Equal(1, Success(await sender.Send(new ListDeletedProducts(new()))).TotalCount);
        Assert.Equal(2, Success(await sender.Send(new GetDeletedProduct(id))).Variants.Count);
        Assert.Equal(DateTimeKind.Utc, Success(await sender.Send(new GetDeletedProduct(id))).DeletedAt!.Value.Kind);
        Assert.Equal(2, Success(await sender.Send(new ListDeletedProductReviews(id))).Reviews.TotalCount);

        await using (var inspect = database.CreateContext())
        {
            Assert.False(await inspect.Products.AnyAsync());
            Assert.False(await inspect.ProductVariants.AnyAsync());
            Assert.False(await inspect.ProductImages.AnyAsync());
            Assert.False(await inspect.ProductReviews.AnyAsync());
            Assert.Empty(await inspect.Set<Dictionary<string, object>>("ProductVariantImages").ToListAsync());
            var raw = await inspect.Products.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).SingleAsync();
            Assert.True(raw.IsDeleted);
            Assert.False(raw.IsActive);
            Assert.NotNull(raw.DeletedAt);
            Assert.Equal(DateTimeKind.Utc, raw.DeletedAt.Value.Kind);
            Assert.Null(raw.DeletedBy);
            Assert.Equal(2, await inspect.ProductVariants.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).CountAsync());
            Assert.Equal(2, await inspect.ProductImages.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).CountAsync());
            Assert.Equal(2, await inspect.ProductReviews.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).CountAsync());
            Assert.Equal(2, await inspect.Set<Dictionary<string, object>>("ProductVariantImages")
                .IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]).CountAsync());
        }

        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new ActivateProduct(id, deleted.Version))).Errors).Kind);
        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new SoftDeleteProduct(id, deleted.Version))).Errors).Kind);
        var restored = Success(await sender.Send(new RestoreProduct(id, deleted.Version)));
        Assert.Equal(ErrorKind.NotFound, Assert.Single((await sender.Send(new GetProduct(id))).Errors).Kind);
        Assert.False(Success(await sender.Send(new GetAdminProduct(id))).IsActive);
        Assert.Equal("catalog.not_deleted", Assert.Single((await sender.Send(new RestoreProduct(id, restored.Version))).Errors).Code);
        var activated = Success(await sender.Send(new ActivateProduct(id, restored.Version)));
        details = Success(await sender.Send(new GetProduct(id)));
        Assert.Equal(activated.Version, details.Version);
        Assert.Single(details.Variants);
        Assert.Equal(2, details.Images.Count);
        Assert.Equal(2, details.ReviewCount);
        Assert.Null(details.DeletedAt);
    }

    [SqlServerFact]
    public async Task Browsing_search_filters_paging_and_admin_visibility_execute_in_sql()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var brand = Brand.Create(BrandId.New(), BrandName.From("Brand"));
        var inactiveBrand = Brand.Create(BrandId.New(), BrandName.From("Inactive"));
        inactiveBrand.Deactivate();
        var parent = Category.Create(CategoryId.New(), CategoryName.From("Parent"));
        var child = Category.Create(CategoryId.New(), CategoryName.From("Child"), parent);
        var first = CatalogTestData.CreateProduct("ALPHA");
        first.ChangeName(ProductName.From("Atlas"));
        first.AssignCategory(parent);
        first.AddReview(ProductReview.Create(ProductReviewId.New(), first.Id, "first-reviewer", ProductReviewRating.From(3), default));
        var second = CatalogTestData.CreateProduct("BETA");
        second.ChangeName(ProductName.From("Alpine"));
        second.AssignBrand(brand);
        second.AssignCategory(child);
        second.SetFeatured(true);
        second.AddReview(ProductReview.Create(ProductReviewId.New(), second.Id, "second-reviewer", ProductReviewRating.From(5), default));
        var inactive = CatalogTestData.CreateProduct("ALPINE-INACTIVE");
        inactive.Deactivate();
        var deleted = CatalogTestData.CreateProduct("ALPINE-DELETED");
        deleted.SoftDelete();
        var literal = CatalogTestData.CreateProduct("PERCENT-MARKER");
        literal.ChangeName(ProductName.From("%Marker"));
        await using (var context = database.CreateContext())
        {
            context.AddRange(first, second, inactive, deleted, literal, inactiveBrand);
            await context.SaveChangesAsync();
        }

        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var search = new ProductSearch(Search: "Al", Sort: ProductSort.Name, Descending: false);
        var page = Success(await sender.Send(new BrowseProducts(search with { PageSize = 1 })));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(second.Id.Value, Assert.Single(page.Items).Id);
        var nextPage = Success(await sender.Send(new BrowseProducts(search with { Page = 2, PageSize = 1 })));
        Assert.Equal(first.Id.Value, Assert.Single(nextPage.Items).Id);
        var ratingSort = new ProductSearch(PageSize: 1, Sort: ProductSort.AverageRating);
        var highestRated = Success(await sender.Send(new BrowseProducts(ratingSort)));
        Assert.Equal(3, highestRated.TotalCount);
        Assert.Equal(second.Id.Value, Assert.Single(highestRated.Items).Id);
        var nextHighestRated = Success(await sender.Send(new BrowseProducts(ratingSort with { Page = 2 })));
        Assert.Equal(first.Id.Value, Assert.Single(nextHighestRated.Items).Id);
        var lowestRated = Success(await sender.Send(new BrowseProducts(ratingSort with { Descending = false })));
        Assert.Equal(literal.Id.Value, Assert.Single(lowestRated.Items).Id);
        Assert.Equal(3, Success(await sender.Send(new ListAdminProducts(search))).TotalCount);
        Assert.Single(Success(await sender.Send(new ListAdminProducts(search, false))).Items);
        Assert.Equal(1, Success(await sender.Send(new ListDeletedProducts(search))).TotalCount);
        Assert.Equal(first.Id.Value, Assert.Single(Success(await sender.Send(new BrowseProducts(new(CategoryId: parent.Id.Value)))).Items).Id);
        Assert.Equal(second.Id.Value, Assert.Single(Success(await sender.Send(new BrowseProducts(new(BrandId: brand.Id.Value)))).Items).Id);
        Assert.Equal(second.Id.Value, Assert.Single(Success(await sender.Send(new BrowseProducts(new(IsFeatured: true)))).Items).Id);
        Assert.Equal(literal.Id.Value, Assert.Single(Success(await sender.Send(new BrowseProducts(new(Search: "%")))).Items).Id);
        Assert.Equal(second.Id.Value, Assert.Single(Success(await sender.Send(new BrowseProducts(new(Search: "BETA")))).Items).Id);
        Assert.Single(Success(await sender.Send(new ListBrands())));
        Assert.Equal(2, Success(await sender.Send(new ListCategories())).Count);
    }

    [SqlServerFact]
    public async Task Deleted_products_and_variants_keep_skus_reserved_in_separate_namespaces()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        product.SoftDelete();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var duplicate = await sender.Send(new CreateProduct("Duplicate", null, "product", 1));
        Assert.Equal("catalog.product_sku_taken", Assert.Single(duplicate.Errors).Code);
        var other = Success(await sender.Send(new CreateProduct("Other", null, "VARIANT-A", 1)));
        var duplicateVariant = await sender.Send(new AddVariant(other.ProductId, other.Version, "Small", "Red", "VARIANT-B"));
        Assert.Equal("catalog.variant_sku_taken", Assert.Single(duplicateVariant.Errors).Code);
        Success(await sender.Send(new AddVariant(other.ProductId, other.Version, "Small", "Red", "PRODUCT")));
    }

    [SqlServerFact]
    public async Task Review_removal_recalculates_rating_and_advances_the_parent_version()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var before = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        var review = product.Reviews.Single(item => item.RatingValue.Value == 5);

        var removed = Success(await sender.Send(new RemoveProductReview(product.Id.Value, before.Version, review.Id.Value)));
        var after = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        Assert.Equal(4m, after.AverageRating);
        Assert.Equal(1, after.ReviewCount);
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal(removed.Version, after.Version);
        var remaining = product.Reviews.Single(item => item.Id != review.Id);
        Assert.Equal("catalog.concurrency",
            Assert.Single((await sender.Send(new RemoveProductReview(product.Id.Value, before.Version, remaining.Id.Value))).Errors).Code);
    }

    [SqlServerFact]
    public async Task Concurrent_child_update_returns_conflict_and_rolls_back_the_entire_command()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var before = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        var executor = scope.ServiceProvider.GetRequiredService<ProductCommandExecutor>();
        var variantId = product.Variants.First().Id;

        var result = await executor.ApplyAsync(product.Id.Value, before.Version, async (loaded, token) =>
        {
            await using var concurrent = database.CreateContext();
            var changed = await concurrent.Products.SingleAsync(item => item.Id == product.Id, token);
            changed.ChangeName(ProductName.From("Concurrent edit"));
            await concurrent.SaveChangesAsync(token);
            loaded.RestockVariant(variantId, 5);
            return Result<Guid?>.Success(null);
        }, CancellationToken.None);

        Assert.Equal("catalog.concurrency", Assert.Single(result.Errors).Code);
        Assert.Empty(scope.ServiceProvider.GetRequiredService<CatalogDbContext>().ChangeTracker.Entries());
        var after = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        Assert.Equal("Concurrent edit", after.Name);
        Assert.Equal(10, after.Variants.Single(item => item.Id == variantId.Value).StockQuantity);
        Assert.NotEqual(before.Version, after.Version);

        // A fresh command in the same scope must not reuse the previously tracked snapshot.
        var restocked = Success(await sender.Send(new RestockVariant(product.Id.Value, after.Version, variantId.Value, 2)));
        Assert.NotEqual(after.Version, restocked.Version);
        Assert.Equal(12, Success(await sender.Send(new GetAdminProduct(product.Id.Value))).Variants.Single(item => item.Id == variantId.Value).StockQuantity);
    }

    [SqlServerFact]
    public async Task Parent_rowversion_advances_even_if_child_command_does_not_change_the_timestamp_value()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProductWriteRepository>();
        var unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
        await unit.BeginAsync(CancellationToken.None);
        var loaded = (await repository.GetForUpdateAsync(product.Id, false, CancellationToken.None))!;
        var version = repository.GetVersion(loaded);
        var updatedAt = loaded.UpdatedAt;
        repository.SetExpectedVersion(loaded, version);
        loaded.RestockVariant(loaded.Variants.First().Id, 1);
        scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Entry(loaded).Property(item => item.UpdatedAt).CurrentValue = updatedAt;
        await unit.CommitAsync(CancellationToken.None);
        Assert.NotEqual(Convert.ToBase64String(version), Convert.ToBase64String(repository.GetVersion(loaded)));
    }

    [SqlServerFact]
    public async Task Failure_cancellation_and_unexpected_faults_discard_pending_changes()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await SeedAsync(database, product);
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var original = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        var executor = scope.ServiceProvider.GetRequiredService<ProductCommandExecutor>();

        var rejected = await executor.ApplyAsync(product.Id.Value, original.Version, loaded =>
        {
            loaded.ChangeName(ProductName.From("Must roll back"));
            return Result<Guid?>.Failure(Error.Conflict("test.rejected", "Rejected."));
        }, CancellationToken.None);
        Assert.False(rejected.IsSuccess);
        Assert.Equal(original.Name, Success(await sender.Send(new GetAdminProduct(product.Id.Value))).Name);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ApplyAsync(product.Id.Value, original.Version, loaded =>
        {
            loaded.ChangeName(ProductName.From("Must roll back"));
            throw new OperationCanceledException();
        }, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() => executor.ApplyAsync(product.Id.Value, original.Version, loaded =>
        {
            loaded.ChangeName(ProductName.From("Must roll back"));
            throw new IOException("Unexpected.");
        }, CancellationToken.None));
        Assert.Empty(scope.ServiceProvider.GetRequiredService<CatalogDbContext>().ChangeTracker.Entries());
        var after = Success(await sender.Send(new GetAdminProduct(product.Id.Value)));
        Assert.Equal(original.Name, after.Name);
        Assert.Equal(original.Version, after.Version);
    }

    [SqlServerFact]
    public async Task A_uniqueness_race_is_translated_to_a_conflict_and_rolled_back()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var provider = database.CreateApplicationProvider();
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<ProductCommandExecutor>();

        var result = await executor.CreateAsync(async token =>
        {
            await using var concurrent = database.CreateContext();
            concurrent.Add(CatalogTestData.CreateProduct("RACE"));
            await concurrent.SaveChangesAsync(token);
            return Result<Product>.Success(CatalogTestData.CreateProduct("RACE"));
        }, CancellationToken.None);

        Assert.Equal("catalog.sku_conflict", Assert.Single(result.Errors).Code);
        await using var inspect = database.CreateContext();
        Assert.Equal(1, await inspect.Products.CountAsync());
    }

    private static T Success<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors.Select(error => error.Code + ": " + error.Message)));
        return result.Value;
    }

    private static async Task SeedAsync(SqlServerTestDatabase database, Product product)
    {
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
    }
}
