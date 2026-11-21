using FluentValidation;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Application.Catalog.Tests;

public sealed class CommandTests
{
    [Fact]
    public async Task Lookup_creation_validates_before_writing_and_rolls_back_failed_commits()
    {
        using var app = new ApplicationHarness();
        var invalid = await app.Sender.Send(new CreateBrand("   "));
        Assert.False(invalid.IsSuccess);
        Assert.Equal(0, app.Store.BeginCalls);

        var brand = await app.Sender.Send(new CreateBrand(" Demo Brand "));
        Assert.True(brand.IsSuccess);
        Assert.Equal("Demo Brand", brand.Value.Name);
        Assert.Single(app.Store.Brands);
        var category = await app.Sender.Send(new CreateCategory(" Shirts "));
        Assert.True(category.IsSuccess);
        Assert.Equal("Shirts", category.Value.Name);
        Assert.Null(category.Value.ParentCategoryId);
        Assert.Single(app.Store.Categories);

        app.Store.CommitFailure = new InvalidOperationException("Simulated storage failure.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Sender.Send(new CreateBrand("Uncommitted Brand")));
        Assert.Single(app.Store.Brands);
        Assert.Equal(1, app.Store.RollbackCalls);
    }

    [Fact]
    public async Task Invalid_command_returns_field_errors_without_opening_a_unit_of_work()
    {
        using var app = new ApplicationHarness();
        var result = await app.Sender.Send(new CreateProduct("", null, "invalid sku", -1));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Field == "Name" && error.Kind == ErrorKind.Validation);
        Assert.Contains(result.Errors, error => error.Field == "SKU");
        Assert.Contains(result.Errors, error => error.Field == "BasePrice");
        Assert.Equal(0, app.Store.BeginCalls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-base64")]
    [InlineData("AQ==")]
    public async Task Invalid_versions_are_rejected_before_loading(string version)
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var result = await app.Sender.Send(new ActivateProduct(app.Store.Stored!.Id.Value, version));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Field == "ExpectedVersion");
        Assert.Equal(0, app.Store.LoadCalls);
    }

    [Fact]
    public async Task Create_commits_once_and_returns_the_generated_id_and_committed_version_without_actor_stamping()
    {
        using var app = new ApplicationHarness();
        var result = await app.Sender.Send(new CreateProduct(" Jacket ", null, " jacket-1 ", 100.125m));
        Assert.True(result.IsSuccess);
        Assert.NotEqual(Guid.Empty, result.Value.ProductId);
        Assert.Equal(app.Store.Stored!.Id.Value, result.Value.ProductId);
        Assert.Equal(app.Store.Token, result.Value.Version);
        Assert.Equal("Jacket", app.Store.Stored.Name.Value);
        Assert.Equal("JACKET-1", app.Store.Stored.SKU.Value);
        Assert.Equal(100.12m, app.Store.Stored.BasePrice.Value);
        Assert.Null(app.Store.Stored.CreatedBy);
        Assert.Null(app.Store.Stored.UpdatedBy);
        Assert.Null(app.Store.Stored.UpdatedAt);
        Assert.Equal(1, app.Store.CommitCalls);
    }

    [Fact]
    public async Task Update_applies_a_valid_final_price_pair_when_old_discount_exceeds_new_base()
    {
        var product = ApplicationHarness.Product();
        product.SetDiscountPrice(ProductPrice.From(80));
        using var app = new ApplicationHarness(product);
        var oldVersion = app.Store.Token;

        var result = await app.Sender.Send(new UpdateProduct(product.Id.Value, oldVersion, "Updated", null, "NEW",
            50, 40, true, null, null));

        Assert.True(result.IsSuccess);
        Assert.Equal(50m, app.Store.Stored!.BasePrice.Value);
        Assert.Equal(40m, app.Store.Stored.DiscountPrice!.Value.Value);
        Assert.True(app.Store.Stored.IsFeatured);
        Assert.NotEqual(oldVersion, result.Value.Version);
        Assert.Equal(app.Store.Token, result.Value.Version);
    }

    [Fact]
    public async Task Missing_or_inactive_new_catalog_assignment_does_not_mutate_the_product()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var product = app.Store.Stored!;
        var inactive = Brand.Create(BrandId.New(), BrandName.From("Inactive"));
        inactive.Deactivate();
        app.Store.Brands.Add(inactive.Id, inactive);

        var result = await app.Sender.Send(new UpdateProduct(product.Id.Value, app.Store.Token, "Changed", null, "NEW",
            10, null, false, inactive.Id.Value, null));
        Assert.False(result.IsSuccess);
        Assert.Equal("catalog.brand_inactive", Assert.Single(result.Errors).Code);
        Assert.Equal("Product", app.Store.Stored!.Name.Value);
        Assert.Equal(0, app.Store.CommitCalls);

        result = await app.Sender.Send(new UpdateProduct(product.Id.Value, app.Store.Token, "Changed", null, "NEW",
            10, null, false, null, Guid.NewGuid()));
        Assert.Equal(ErrorKind.NotFound, Assert.Single(result.Errors).Kind);
        Assert.Equal(2, app.Store.RollbackCalls);
    }

    [Fact]
    public async Task An_existing_inactive_assignment_can_be_retained()
    {
        var product = ApplicationHarness.Product();
        var brand = Brand.Create(BrandId.New(), BrandName.From("Brand"));
        product.AssignBrand(brand);
        brand.Deactivate();
        using var app = new ApplicationHarness(product);

        var result = await app.Sender.Send(new UpdateProduct(product.Id.Value, app.Store.Token, "Changed", null,
            "NEW", 100, null, false, brand.Id.Value, null));

        Assert.True(result.IsSuccess);
        Assert.Equal(brand.Id, app.Store.Stored!.Brand!.Id);
    }

    [Fact]
    public async Task Stock_retries_with_an_old_version_cannot_apply_twice()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var productId = app.Store.Stored!.Id.Value;
        var variantId = app.Store.Stored.Variants.Single().Id.Value;
        var request = new RestockVariant(productId, app.Store.Token, variantId, 5);

        var first = await app.Sender.Send(request);
        var repeated = await app.Sender.Send(request);

        Assert.True(first.IsSuccess);
        Assert.Equal("catalog.concurrency", Assert.Single(repeated.Errors).Code);
        Assert.Equal(15, app.Store.Stored!.Variants.Single().StockQuantity.Value);
        Assert.Equal(1, app.Store.CommitCalls);
    }

    [Fact]
    public async Task Insufficient_stock_and_overflow_return_conflicts_without_saving()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var product = app.Store.Stored!;
        var variantId = product.Variants.Single().Id.Value;

        var insufficient = await app.Sender.Send(new ReduceVariantStock(product.Id.Value, app.Store.Token, variantId, 11));
        var overflow = await app.Sender.Send(new RestockVariant(product.Id.Value, app.Store.Token, variantId, int.MaxValue));

        Assert.Equal("catalog.insufficient_stock", Assert.Single(insufficient.Errors).Code);
        Assert.Equal("catalog.stock_overflow", Assert.Single(overflow.Errors).Code);
        Assert.Equal(10, app.Store.Stored!.Variants.Single().StockQuantity.Value);
        Assert.Equal(0, app.Store.CommitCalls);
    }

    [Fact]
    public async Task Deleted_products_are_hidden_from_normal_commands_and_restore_to_inactive_state()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var id = app.Store.Stored!.Id.Value;
        var deleted = await app.Sender.Send(new SoftDeleteProduct(id, app.Store.Token));
        Assert.True(deleted.IsSuccess);
        Assert.True(app.Store.Stored!.IsDeleted);
        Assert.Null(app.Store.Stored.DeletedBy);
        Assert.False(app.Store.Stored.IsActive);

        var hidden = await app.Sender.Send(new ActivateProduct(id, deleted.Value.Version));
        var repeated = await app.Sender.Send(new SoftDeleteProduct(id, deleted.Value.Version));
        Assert.Equal(ErrorKind.NotFound, Assert.Single(hidden.Errors).Kind);
        Assert.Equal(ErrorKind.NotFound, Assert.Single(repeated.Errors).Kind);

        var restored = await app.Sender.Send(new RestoreProduct(id, deleted.Value.Version));
        Assert.True(restored.IsSuccess);
        Assert.False(app.Store.Stored!.IsDeleted);
        Assert.False(app.Store.Stored.IsActive);
        Assert.Null(app.Store.Stored.DeletedAt);
        var invalidRestore = await app.Sender.Send(new RestoreProduct(id, restored.Value.Version));
        Assert.Equal("catalog.not_deleted", Assert.Single(invalidRestore.Errors).Code);
    }

    [Fact]
    public async Task Reserved_skus_are_rejected_for_both_product_and_variant_commands()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        app.Store.ReservedProductSkus.Add("TAKEN");
        app.Store.ReservedVariantSkus.Add("TAKEN-VARIANT");

        var product = await app.Sender.Send(new CreateProduct("Product", null, "taken", 1));
        var variant = await app.Sender.Send(new AddVariant(app.Store.Stored!.Id.Value, app.Store.Token,
            "Small", "Red", "taken-variant"));

        Assert.Equal("catalog.product_sku_taken", Assert.Single(product.Errors).Code);
        Assert.Equal("catalog.variant_sku_taken", Assert.Single(variant.Errors).Code);
        Assert.Equal(0, app.Store.CommitCalls);
    }

    [Fact]
    public async Task Expected_failure_discards_mutations_and_database_conflicts_are_structured()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var id = app.Store.Stored!.Id.Value;
        var result = await app.Executor.ApplyAsync(id, app.Store.Token, product =>
        {
            product.ChangeName(ProductName.From("Must not persist"));
            return Result<Guid?>.Failure(Error.Conflict("test.conflict", "Rejected."));
        }, CancellationToken.None);
        Assert.False(result.IsSuccess);
        Assert.Equal("Product", app.Store.Stored!.Name.Value);
        Assert.Equal(1, app.Store.RollbackCalls);

        app.Store.CommitFailure = new CatalogWriteConflictException("catalog.concurrency", "Changed concurrently.");
        result = await app.Sender.Send(new DeactivateProduct(id, app.Store.Token));
        Assert.Equal("catalog.concurrency", Assert.Single(result.Errors).Code);
        Assert.True(app.Store.Stored!.IsActive);
    }

    [Fact]
    public async Task Cancellation_and_unexpected_faults_propagate_after_discarding_changes()
    {
        using var app = new ApplicationHarness(ApplicationHarness.Product());
        var id = app.Store.Stored!.Id.Value;
        await Assert.ThrowsAsync<IOException>(() => app.Executor.ApplyAsync(id, app.Store.Token, product =>
        {
            product.ChangeName(ProductName.From("Must not persist"));
            throw new IOException("Unexpected failure.");
        }, CancellationToken.None));
        Assert.Equal("Product", app.Store.Stored!.Name.Value);
        app.Store.CommitFailure = new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Sender.Send(new DeactivateProduct(id, app.Store.Token)));
        Assert.True(app.Store.Stored!.IsActive);
        Assert.Equal(2, app.Store.RollbackCalls);
    }

    [Fact]
    public async Task Validation_behavior_awaits_async_rules_and_does_not_invoke_the_handler_on_failure()
    {
        var validator = new InlineValidator<Probe>();
        validator.RuleFor(probe => probe.Value).MustAsync(async (_, token) =>
        {
            await Task.Delay(1, token);
            return false;
        });
        var behavior = new ValidationBehavior<Probe, Result<string>>([validator]);
        var invoked = false;

        var result = await behavior.Handle(new Probe("value"), _ =>
        {
            invoked = true;
            return Task.FromResult(Result<string>.Success("called"));
        }, CancellationToken.None);

        Assert.False(invoked);
        Assert.Equal(ErrorKind.Validation, Assert.Single(result.Errors).Kind);
    }

    private sealed record Probe(string Value) : ICommand<string>;
}
