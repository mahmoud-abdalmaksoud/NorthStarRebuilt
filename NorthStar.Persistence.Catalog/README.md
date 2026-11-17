# Catalog persistence

This .NET 10 project maps the existing domain classes directly to SQL Server through
EF Core 10. Each of the six domain entities has its own `IEntityTypeConfiguration<T>`
class in `Configurations`. `CatalogDbContext` discovers them from this assembly.
The domain project has no EF Core dependency.
Persistence now implements the [application layer's ports](../NorthStar.Application.Catalog/README.md),
including an atomic command unit of work and keyless read mappings in the same scoped
`CatalogDbContext`. The application remains independent of EF Core.

`ProductWriteRepository`, `ProductReadRepository`, and `CatalogUnitOfWork` receive
that context through dependency injection. Query handlers use `IProductReadRepository`;
command handlers use the command executor with the write repository and unit of work.
Reads share the current transaction, while only the unit of work saves and commits
commands. The keyless mappings target the existing tables as read-only sources;
they add no physical tables or SQL views.

`ProductReadRepository.ListAsync` uses EF Core's keyless mappings for search and paging.
Detail, review, brand, and category reads use parameterized Dapper SQL on the context's
connection and current transaction, honoring its configured command timeout and cancellation.
Detail and review queries batch their result sets into one database round trip per call.
These SQL queries explicitly enforce product visibility and restore UTC timestamp kinds,
since EF query filters and value converters do not run for Dapper reads.

## Registration

Reference this project from the consuming application, then register the context:

```csharp
using NorthStar.Persistence.Catalog;

services.AddCatalogPersistence(connectionString);
```

The registration method requires a connection string containing a server and database.
It parses the string without opening a connection. It does not create a database,
apply migrations, or register an audit interceptor. An optional SQL Server options
callback allows a consuming integration to select its migration assembly.
The existing web host registers persistence through
[Catalog Infrastructure](../NorthStar.Infrastructure.Catalog/README.md), which owns
migrations, design-time tooling, configuration validation and readiness.
Use `AddCatalogApplication()` alongside this registration to send CQRS requests.

## Storage model

- Tables: `Products`, `ProductVariants`, `ProductImages`, `ProductReviews`, `Brands`,
  `Categories`, and the `ProductVariantImages` join table.
- Typed entity IDs map to `uniqueidentifier`. Keys are application-generated;
  EF never replaces the IDs supplied by domain factories.
- Scalar value objects map to single columns and are reconstructed using their
  existing `From` factories. Nullable prices and parent IDs remain nullable.
- Text lengths use the corresponding domain constants. Audit users and review user
  IDs have no additional database length limit.
- Monetary columns are `decimal(18,2)`, so stored amounts must fit 16 integer digits
  and two fractional digits. Average ratings use `decimal(3,2)`.
- Timestamps use `datetime2(7)` with a converter restoring UTC `DateTime.Kind` on reads.
  Null modification timestamps stay null. No database timestamp defaults are added.
- Common identity/audit mappings are reused per entity. The generic `Entity<TId>`
  base is not registered as an EF entity or represented by an inheritance table.
- Product SKU and variant SKU each have a globally unique index in their own table.
  A SKU may occur in both tables for different products; the domain still prevents a
  product from sharing its own SKU with one of its variants.
- Checks enforce nonnegative prices, valid discounts, stock and image sort order,
  rating ranges, and direct category self-parenting.
- Products also store `IsDeleted`, nullable `DeletedAt`/`DeletedBy`, and a SQL Server
  `RowVersion` concurrency token. The application exposes versions as Base64 strings.
  A product-name index supports the read side's prefix search.

Value conversions preserve the domain's scalar types without adding EF annotations.
See Microsoft's [value conversion guidance](https://learn.microsoft.com/en-us/ef/core/modeling/value-conversions).

## Relationships and deletion

Products have required one-to-many ownership of variants, images, and reviews.
Their relationships use the existing typed `ProductId` properties and database
cascade relationships. Removing a tracked child from its product deletes the orphan.
Tracked physical product deletion is rejected by the context. Application deletion
updates the product's soft-delete state and retains its children.

Product brand and category are optional references with typed shadow foreign keys
named `BrandId` and `CategoryId`. Category's optional `ParentCategoryId` references
another category through `ParentCategory`; it has no inverse child collection.
These relationships use `ClientNoAction`, so deleting a referenced catalog entity
fails rather than deleting dependents or silently clearing their foreign keys.
Clear/reassign the reference through the domain first when deletion is intended.

An image can be linked to several variants of its product. The join table has key
`(ProductId, ProductVariantId, ProductImageId)` and two composite foreign keys to
`(ProductId, Id)` on variants and images. This enforces matching product ownership
even for direct database writes. Variants cascade deletion to join rows. Images use
client cascading and database `NO ACTION` to avoid SQL Server multiple cascade paths.
Load affected links before removing an individual image. The physical cascade paths
remain part of the schema, but the application exposes no hard-delete product command.

Long category cycles and rules spanning multiple rows, such as primary-image
selection and the review average, continue to be maintained by domain operations.
There are no triggers. Product rowversion protects aggregate commands, including
child-only changes, through an explicitly concurrency-checked parent UPDATE.

The named `SoftDeletion` global filter covers products, variants, images, reviews,
and the shared join entity. Explicit restore/deleted-product reads selectively disable
that filter. Active-only visibility belongs to normal browsing queries; admin queries
and commands can access inactive products. Query filters are not authorization checks.

## Loading aggregates for changes

The read-only collection navigations use their existing private backing fields.
EF can materialize and track them without adding public setters or child mutation
methods. See Microsoft's [backing-field guidance](https://learn.microsoft.com/en-us/ef/core/modeling/backing-field).

Load the product state required for its invariants before invoking mutations:

```csharp
var product = await context.Products
    .Include(product => product.Variants).ThenInclude(variant => variant.VariantImages)
    .Include(product => product.Images)
    .Include(product => product.Reviews)
    .Include(product => product.Brand)
    .Include(product => product.Category)
    .AsSplitQuery()
    .SingleAsync(product => product.Id == productId);

product.ReduceVariantStock(variantId, 1);
await context.SaveChangesAsync();
```

The context does not lazy-load or automatically include navigations. For category
reparenting, explicitly load the proposed parent's complete ancestor chain; the
domain rejects an incomplete chain. Coordinate concurrent hierarchy changes at the
application/database boundary.
For application requests, prefer the CQRS handlers: the write repository loads this
complete state, supplies the caller's expected version, and commits atomically. The
low-level example above only uses EF's version from when that context loaded the row.

When querying converted value objects, compare the complete value object, for
example `product.SKU == ProductSku.From(sku)`. Accessing `.Value` inside a query is
not generally translatable by a scalar value converter.
The query adapter uses internal primitive/keyless read mappings instead, so text
search, ordering, and paging execute on SQL Server.

## User auditing

`CreatedAt` and `UpdatedAt` remain domain-managed. `CreatedBy` and `UpdatedBy` are
persisted exactly as supplied; saving does not invent an actor or overwrite timestamps.

The consuming application can stamp tracked inserted/modified entities through
`IAuditableEntity.SetCreatedBy` and `SetUpdatedBy` before saving. Include changed
aggregate children, and preserve the immutable creator on modifications. Review
`UserId` is its business author and is independent of the actor saving changes.
An authentication-aware save interceptor can be added separately later.
The current application deliberately defers this stamping too; it has no current-user
or permission dependency and leaves user-audit metadata as supplied.

## Schema delivery

The initial migration and snapshot live in
[Catalog Infrastructure](../NorthStar.Infrastructure.Catalog/README.md).
The host's Development-only `--initialize-catalog` command now applies migrations;
normal startup leaves databases unchanged. Databases previously created with
`EnsureCreated` require explicit schema verification and history-only adoption.
Older schemas need separately reviewed upgrades for missing definitions such as
`Products.IsDeleted`, `DeletedAt`, `DeletedBy`, `RowVersion` and the name index.
`EnsureCreated` remains a persistence-test utility and does not upgrade databases.
The [clothing catalog seed](../scripts/README.md) creates sample rows through HTTP.

## Tests

Run all checks from the solution root:

```powershell
dotnet test NorthStarRebuilt.slnx --configuration Release
dotnet build NorthStarRebuilt.slnx --configuration Release --no-restore --warnaserror
```

`CatalogModelTests` checks the SQL Server model and generated creation script without
connecting. `CatalogTrackingTests` checks EF graph tracking, backing fields, joins,
insertions, and orphan deletion without claiming a database round trip.

`CatalogPersistenceTests` and `ApplicationPersistenceTests` use an actual SQL Server connection. By default they probe
`(localdb)\\MSSQLLocalDB`; when unavailable, those tests are explicitly skipped.
To run them against another test server, set a process-local connection template:

```powershell
$env:NORTHSTAR_TEST_SQLSERVER = "Server=YOUR_TEST_SERVER;Integrated Security=True;TrustServerCertificate=True"
dotnet test NorthStar.Persistence.Catalog.Tests --configuration Release
```

A supplied connection is not silently skipped when unavailable: connection or schema
failures fail the tests. The login must be able to create and drop test databases.
The fixture replaces the template database with a fresh
`NorthStarCatalogTests_<GUID>` name, rejects `AttachDbFilename`, and deletes only the
database it successfully created. It never reuses an application database.
Tables are created using `EnsureCreated` inside these isolated test databases;
no migration is generated or applied to an application database.

The separate Infrastructure SQL suite exercises migration creation, repeatability,
rollback, explicit history-only adoption and readiness in isolated databases.

The SQL Server suite covers aggregate round trips, nullable values, UTC/audit metadata,
typed-ID and value-object queries, category moves, shared images, cross-product image
rejection, global SKU uniqueness, check constraints, child removal, and delete behavior.
A passing model test is not a substitute for a successful SQL Server integration run.
