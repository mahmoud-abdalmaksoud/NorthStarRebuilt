# Catalog HTTP API

This .NET 10 class library exposes the existing Catalog application through MVC
controllers. `NorthStarRebuilt` remains the only executable host.

Controllers map HTTP contracts and dispatch through `ISender.Send`, including
the application validation pipeline. They use the shared API error format.
Commands use the write repository and unit of work; queries use the read repository.
All repositories share one scoped `CatalogDbContext`. No controller uses EF Core,
opens transactions, or saves changes.

## Start the host

Configure a SQL Server database with the current catalog schema, then supply
`ConnectionStrings:Catalog`. Development defaults to the Windows-authenticated
`(localdb)\TestDB` database `NorthStarClothingDev`. For another database:

```powershell
dotnet user-secrets set "ConnectionStrings:Catalog" "Server=YOUR_SERVER;Database=YOUR_CATALOG;Integrated Security=True;TrustServerCertificate=True" --project NorthStarRebuilt
dotnet run --project NorthStarRebuilt --launch-profile http
```

Alternatively set `ConnectionStrings__Catalog` in the process environment.
Startup fails clearly if the setting is missing or lacks a server/database.
Registration validates configuration without opening a connection.
Configure `Jwt:SecretKey` before starting the host. [Authentication setup](../NorthStar.Infrastructure.Auth/README.md)

The host registers `AddCatalogApplication()`, `AddCatalogInfrastructure(configuration)`,
and `AddControllers().AddCatalogApi()`, then calls `MapControllers()`.
The original `GET /` still returns `Hello World!`.

Development exposes OpenAPI JSON at `/openapi/v1.json` and Swagger UI at
`/swagger`. Both are unavailable outside Development.
The document uses the built-in OpenAPI generator; Swagger UI displays that document.

The explicit Development-only `--initialize-catalog` command applies catalog
migrations, then exits. Normal startup does not create databases or apply schema
updates. See the [clothing seed instructions](../scripts/README.md) and
[Infrastructure migration/adoption guide](../NorthStar.Infrastructure.Catalog/README.md).
`GET /health/live` checks host availability without SQL; `GET /health/ready` checks
SQL connectivity and matching migration history. They return plain text status only.

## Routes

Public browsing and lookup routes accept anonymous requests. Routes under
`/api/catalog/admin` require a JWT for an account with the `Admin` role.
Sign in through [the Auth API](../NorthStar.Api.Auth/README.md) to obtain the token.

| Method | Route | Behavior |
| --- | --- | --- |
| GET | `/api/catalog/products` | Browse active, nondeleted products |
| GET | `/api/catalog/products/{productId}` | Active product details with active variants |
| GET | `/api/catalog/products/{productId}/reviews` | Browse reviews; author IDs remain null |
| GET | `/api/catalog/admin/products` | List nondeleted products, including inactive |
| GET | `/api/catalog/admin/products/{productId}` | Nondeleted details including inactive variants |
| GET | `/api/catalog/admin/products/{productId}/reviews` | Nondeleted product reviews including author IDs |
| GET | `/api/catalog/admin/products/deleted` | List deleted products only |
| GET | `/api/catalog/admin/products/deleted/{productId}` | Deleted aggregate details |
| GET | `/api/catalog/admin/products/deleted/{productId}/reviews` | Deleted product reviews |
| GET | `/api/catalog/brands` | Active brand lookup |
| GET | `/api/catalog/categories` | Active category lookup with parent ID only |
| POST | `/api/catalog/admin/products` | Create a product |
| POST | `/api/catalog/admin/brands` | Create an active brand from `{ "name": "..." }` |
| POST | `/api/catalog/admin/categories` | Create an active root category from `{ "name": "..." }` |
| POST | `/api/catalog/admin/products/{productId}/reviews` | Add a review using `userId`, `rating`, optional `comment`, and `If-Match` |
| PUT | `/api/catalog/admin/products/{productId}` | Replace editable product fields |
| PUT | `/api/catalog/admin/products/{productId}/status` | Activate/deactivate using `{ "isActive": true }` |
| DELETE | `/api/catalog/admin/products/{productId}` | Soft delete; retain children and reserve SKUs |
| POST | `/api/catalog/admin/products/deleted/{productId}/restore` | Restore into inactive state |
| POST | `/api/catalog/admin/products/{productId}/variants` | Add a variant |
| PUT | `/api/catalog/admin/products/{productId}/variants/{variantId}` | Replace variant details |
| DELETE | `/api/catalog/admin/products/{productId}/variants/{variantId}` | Remove a variant |
| PUT | `/api/catalog/admin/products/{productId}/variants/{variantId}/status` | Set variant activation |
| POST | `/api/catalog/admin/products/{productId}/variants/{variantId}/stock/restock` | Add positive `quantity` |
| POST | `/api/catalog/admin/products/{productId}/variants/{variantId}/stock/reduce` | Subtract positive `quantity` |
| PUT | `/api/catalog/admin/products/{productId}/variants/{variantId}/images/{imageId}` | Assign an existing product image |
| DELETE | `/api/catalog/admin/products/{productId}/variants/{variantId}/images/{imageId}` | Remove an image assignment |
| POST | `/api/catalog/admin/products/{productId}/images` | Add an image URL |
| PUT | `/api/catalog/admin/products/{productId}/images/{imageId}` | Replace URL and sort order |
| DELETE | `/api/catalog/admin/products/{productId}/images/{imageId}` | Remove an image and its assignments |
| PUT | `/api/catalog/admin/products/{productId}/images/{imageId}/primary` | Select primary image |
| DELETE | `/api/catalog/admin/products/{productId}/reviews/{reviewId}` | Moderate a review |

Product list queries accept flat parameters: `page` (default 1), `pageSize`
(default 20, maximum 100), `search` (name/SKU prefix), `brandId`, `categoryId`,
`isFeatured`, `sort` (`createdAt`, `name`, `sku`, `basePrice`), and `descending`
(default true). Only the nondeleted admin list accepts `isActive`.
Review lists accept `page` and `pageSize`. DTOs are returned directly, with
camelCase JSON and string enum serialization.

There is no PATCH, bulk operation, physical product deletion, child-specific detail
endpoint, review editing, brand/category editing/deletion, or file upload.

## Requests and optimistic concurrency

Create example:

```http
POST /api/catalog/admin/products
Content-Type: application/json

{ "name": "Jacket", "sku": "JACKET", "basePrice": 100 }
```

Creation returns `201 Created`, a Location pointing to the admin product detail
route, and a `ProductMutationResult` containing `productId`, `version`, and nullable
`resourceId`. All other successful mutations return `200 OK` with that receipt;
child creation supplies its ID as `resourceId`.

Product detail GETs and every successful mutation return a quoted strong `ETag`.
Every existing-product mutation requires the current product ETag as `If-Match`,
including child changes, soft deletion, and restoration:

```http
PUT /api/catalog/admin/products/{productId}/status
Content-Type: application/json
If-Match: "AAAAAAAAAAE="

{ "isActive": false }
```

The inner token is the existing Base64 SQL Server rowversion (exactly 8 bytes).
Missing/blank headers return 428. Weak tags, wildcard tags, multiple tags,
unquoted tags, and malformed tokens return 400. A stale valid token returns 412.
Use the new ETag after every successful mutation. Body `version` fields remain
available for existing clients; `ExpectedVersion` is never a request-body field.
Route identifiers and the If-Match header are authoritative.

Product PUT replaces name, description, SKU, base/discount prices, featured flag,
brand, and category. Null/omitted optional fields clear the corresponding values.
It does not change activation or aggregate children. Variant PUT replaces its
details and nullable price override; stock and activation have separate operations.
Request DTOs are in [Contracts](Contracts); application validators enforce domain
input limits without duplicating those rules in controllers.

## Errors

Errors use `application/problem+json`:

```json
{
  "type": "about:blank",
  "title": "Precondition Failed",
  "status": 412,
  "instance": "/api/catalog/admin/products/...",
  "errors": [
    { "code": "catalog.concurrency", "message": "The product was modified by another request.", "field": null }
  ],
  "traceId": "..."
}
```

Application validation and MVC binding failures return 400; missing or
scope-invisible resources return 404; domain/SKU conflicts return 409; concurrency
conflicts return 412. Unexpected exceptions return a generic 500 in every environment
and are logged on the server. Cancellation flows into MediatR and persistence;
aborted requests are not converted into unexpected application failures.

## Tests

```powershell
dotnet test NorthStar.Api.Catalog.Tests --configuration Release
dotnet test NorthStarRebuilt.slnx --configuration Release
dotnet build NorthStarRebuilt.slnx --configuration Release --warnaserror
```

HTTP contract tests use the real host and an isolated dispatcher replacement to
verify all command/query mappings, binding, preconditions, error shapes, cancellation,
configuration, and development-only documentation without a database connection.

SQL Server HTTP tests use the real host, MediatR validators/handlers, repositories,
unit of work, and SQL Server. They cover aggregate persistence, shared images, stock,
failed mutations, rowversion conflicts, nullable values, UTC/audit preservation,
soft-delete/restore visibility, SKU reservation, filtering/paging, lookups, and
review moderation. They share the persistence fixture source, not its test assembly.

By default SQL tests probe LocalDB and explicitly skip if unavailable. Set
`NORTHSTAR_TEST_SQLSERVER` to a test server connection to require database execution.
Each test creates and drops only its own `NorthStarCatalogTests_<GUID>` database,
regardless of the database specified in the template. Existing application databases
are never reused or removed. See [test setup](../NorthStar.Persistence.Catalog/README.md#tests).

