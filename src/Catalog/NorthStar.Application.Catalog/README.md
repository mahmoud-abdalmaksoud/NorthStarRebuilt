# Catalog application

The .NET 10 application layer implements CQRS with MediatR **12.5.0** and
FluentValidation **12.2.0**. It references the domain and declares persistence ports.
The persistence project implements those ports; application handlers do not depend
on EF Core, SQL Server, or `IQueryable`.

The persistence paths are:

- Commands: handler → `ProductCommandExecutor` → `IProductWriteRepository` and
  `ICatalogUnitOfWork` → `CatalogDbContext`.
- Queries: handler → `IProductReadRepository` → the same `CatalogDbContext`.

All three persistence implementations share one scoped context and connection.
Read calls participate in its current transaction; the unit of work owns saving,
commit, rollback, and cleanup. Keyless read mappings remain untracked.

MediatR 12.5.0 is intentionally pinned to its
[Apache 2.0 release](https://raw.githubusercontent.com/LuckyPennySoftware/MediatR/v12.5.0/LICENSE).
It is an older major version, selected during design.

## Registration and use

Register both layers in the consuming application:

```csharp
using NorthStar.Application.Catalog;
using NorthStar.Persistence.Catalog;

services.AddCatalogApplication();
services.AddCatalogPersistence(connectionString);
```

Send requests through MediatR so the validation behavior executes:

```csharp
var created = await sender.Send(
    new CreateProduct("Jacket", "Water resistant", "JACKET", 100m),
    cancellationToken);

if (created.IsSuccess)
{
    var changed = await sender.Send(
        new AddVariant(created.Value.ProductId, created.Value.Version,
            "Large", "Blue", "JACKET-BLUE-L", StockQuantity: 10),
        cancellationToken);
}
```

The [Catalog API](../NorthStar.Api.Catalog/README.md) dispatches these requests
through MediatR, and the existing web host registers all three layers.
Authentication/authorization services, permission checks, and automatic user-audit
stamping remain deferred.
The `Admin` query names select visibility; they do not authorize a caller.
The API chooses the appropriate request; access control will be integrated separately.

## Commands

Requests live under `Products.Commands`, with one handler and validator per request:

| Area | Requests |
| --- | --- |
| Product | `CreateProduct`, `UpdateProduct`, `ActivateProduct`, `DeactivateProduct` |
| Product lifecycle | `SoftDeleteProduct`, `RestoreProduct` |
| Variants | `AddVariant`, `UpdateVariant`, `RemoveVariant`, `SetVariantActive` |
| Inventory | `RestockVariant`, `ReduceVariantStock` |
| Images | `AddProductImage`, `UpdateProductImage`, `RemoveProductImage`, `SetPrimaryProductImage` |
| Variant images | `AssignVariantImage`, `RemoveVariantImage` |
| Review moderation | `RemoveProductReview` |
| Review creation | `AddProductReview` |
| Lookup creation | `CreateBrand`, `CreateCategory` |

Creation generates IDs in the application. Mutation responses contain the product
ID, committed version, and a resource ID when a child is created or targeted.
`UpdateProduct` replaces all editable root fields: name, description, SKU, base and
discount prices, featured status, brand, and category. It is not a PATCH operation.
Stock changes are positive deltas, not replacements. Review creation recalculates
the product average through the domain and requires the current product version.
Brand/category creation uses `CatalogLookupCommandExecutor` and the same write
repository/unit of work; it returns the created lookup. Categories are created as
roots. Review editing and brand/category editing/deletion remain deferred.

New brand/category assignments must refer to existing active records. An unchanged
assignment may be retained after its record becomes inactive, and either assignment
can be cleared. Product and variant SKUs are normalized and checked in their separate
global namespaces, including rows belonging to deleted products. SQL unique indexes
remain the final protection against races.

## Command execution and failures

`ProductCommandExecutor` starts one unit of work, loads the entire aggregate,
executes the mutation, and commits once. A failed result rolls back and clears
tracked changes. Unexpected exceptions and cancellation propagate after cleanup.

Full write loading includes variants, product images, variant-image links, reviews,
brand, and category. This preserves the existing aggregate invariants, including the
review average. Loading all reviews is an explicit v1 tradeoff; operation-specific
loading or revised rating aggregation can be introduced later.

Every existing-product command requires `ExpectedVersion`: a Base64-encoded,
8-byte SQL Server rowversion from a prior query or mutation response. The executor
checks it against the loaded version, and the repository supplies it as EF's original
concurrency value for the UPDATE. Child-only operations also force a parent UPDATE,
so they check and advance the product version even if its timestamp value is unchanged.
Responses read the refreshed version after commit.

There are no automatic mutation retries or durable idempotency receipts. A repeated
inventory request with its old version returns a conflict rather than applying twice.
A duplicate creation returns a SKU conflict; the caller must inspect current state
rather than blindly retry.

`Result<T>` contains either a value or errors with `Code`, `Message`, `Kind`, and
optional `Field`. Accessing `Value` on failure throws. Expected error kinds are
`Validation`, `NotFound`, and `Conflict`; no transport status codes are embedded.
Examples include `catalog.validation`, `catalog.not_found`, `catalog.concurrency`,
`catalog.product_sku_taken`, `catalog.variant_sku_taken`, `catalog.sku_conflict`,
`catalog.insufficient_stock`, and `catalog.not_deleted`.

Each request has a FluentValidation validator. The MediatR behavior runs
`ValidateAsync` before invoking the handler; database-dependent business checks stay
in handlers/services. Domain value objects are constructed after input validation.
Prices must also fit the database's `decimal(18,2)` range. Unexpected persistence
faults are not hidden behind a generic business error.

## Product soft deletion

Only `Product` gains deletion state: `IsDeleted`, `DeletedAt`, and nullable
`DeletedBy`. Deletion sets the flag, records UTC deletion time, deactivates the root,
and retains its children and SKUs. Restoration clears deletion metadata and leaves
the root inactive; activation is a separate command. User auditing is deferred, so
these commands do not invent a deleting actor.

Normal commands cannot load deleted products and return not found, including a
repeated delete. Restore explicitly loads deleted state; restoring an undeleted
product returns a conflict. Both operations require the expected version.
Normal domain mutations also reject deleted products until restoration.

The named `SoftDeletion` EF filters cover products, variants, images, reviews,
and variant-image links in both domain and keyless read mappings. Only explicit deleted-product
queries/restore disable that named filter. Active visibility is query-specific, so
admin commands can still edit inactive products. Tracked physical product deletion
is rejected by `CatalogDbContext`; variant/image/review removal remains physical.
The application does not expose bulk SQL deletion.

## Queries

Requests live under `Products.Queries`:

| Visibility | Product list | Details | Paged reviews |
| --- | --- | --- | --- |
| Normal | `BrowseProducts` | `GetProduct` | `ListProductReviews` |
| Admin | `ListAdminProducts` | `GetAdminProduct` | `ListAdminProductReviews` |
| Deleted | `ListDeletedProducts` | `GetDeletedProduct` | `ListDeletedProductReviews` |

Normal queries return only active, non-deleted products. Normal details return
active variants only. Admin queries include inactive products/variants but exclude
deleted products. Deleted queries return deleted products only, including their
retained children. Missing/invisible roots yield not found for details and reviews.
Normal review DTOs omit the author's user ID; admin/deleted review DTOs include it.

Lists return summaries, details return images/variants plus rating and review count,
and review content is paged separately. Product responses include the current version.
The optional lookup requests `ListBrands` and `ListCategories` return active records;
category lookups include the parent ID, without category CRUD or a child collection.

`ProductSearch` uses page 1 and 20 items by default, with a maximum size of 100.
It supports literal prefix search on name/SKU, brand, exact category (not descendants),
and featured status. Admin listing additionally accepts an active-status filter.
Sorting is allowlisted to creation date, name, SKU, and base price, followed by ID
as a stable tie-breaker. The default is newest first. Search follows the existing
database collation. Reviews sort newest first, then by ID.

Persistence implements `IProductReadRepository` with internal keyless primitive
read mappings inside the same scoped `CatalogDbContext` used by the write repository
and unit of work. It does not create a second context, database, replica, or SQL views.
This allows text filters, ordering, counts, and paging to execute in SQL without
querying members of converted domain value objects or loading entire aggregates.

## Persistence, auditing, and delivery

Timestamps remain domain-managed. User-audit fields are nullable and are preserved
as supplied; this delivery adds no current-user provider or automatic stamping.
A future authentication-aware save integration can use the existing audit contract.

The mappings now require `Products.IsDeleted`, `DeletedAt`, `DeletedBy`, and a
`RowVersion` column, plus the product-name search index.
[Catalog Infrastructure](../NorthStar.Infrastructure.Catalog/README.md) now owns
migrations, design-time tooling and readiness. Deployment is explicit; the host
does not migrate on normal startup. Existing `EnsureCreated` databases require
schema verification and history-only adoption; older schemas require a separately
reviewed upgrade. Persistence tests still use `EnsureCreated` for isolated databases.

Run `dotnet test NorthStarRebuilt.slnx --configuration Release` for application,
domain, and persistence tests. SQL Server tests use `NORTHSTAR_TEST_SQLSERVER` or
a usable default LocalDB instance. See the
[persistence testing instructions](../NorthStar.Persistence.Catalog/README.md#tests).
