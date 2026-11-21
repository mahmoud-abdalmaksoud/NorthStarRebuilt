# Shopping Cart Module

Cart stores one shopping cart per authenticated account. The API supports reading the
cart, adding products, setting quantities, removing items, and clearing the cart.

## Architecture

| Layer | Catalog reference | Cart implementation |
| --- | --- | --- |
| Domain | `NorthStar.Domain.Products` uses sealed aggregates, factory methods, typed IDs, validated value objects, and private collections for variants, images, and reviews. | `NorthStar.Domain.Cart` owns cart identity, ownership, quantities, and totals. The aggregate permits one item per product. |
| Application | `NorthStar.Application.Catalog` uses MediatR commands and queries, separate repository contracts, DTOs, FluentValidation, and shared application results. | `NorthStar.Application.Cart` follows the same request pipeline and has a scoped cart repository and unit of work. |
| SQL Server | `NorthStar.Persistence.Catalog` owns its context, entity mappings, relationships, and read projections. Catalog Infrastructure ships the migrations and design-time factory. | `NorthStar.Persistence.Cart` owns `CartDbContext`, its EF mappings, and write concurrency. Cart Infrastructure ships independent migrations for the shared SQL Server database. |
| HTTP | Catalog MVC controllers dispatch through `ISender` and map failures through shared Problem Details. The composition root registers each module and its MVC application part. | `NorthStar.Api.Cart` uses the same host, JWT policy, MVC conventions, and problem responses. |
| Tests | Catalog uses xUnit, DI-based application tests, and `WebApplicationFactory` and SQL Server integration tests with isolated databases. | Cart adds domain, application, and integration suites and shares the host and SQL test fixtures. |

Cart Application calls Catalog's `ICartProductCatalog` public contract. Catalog
implements the batch lookup using its own read model and supplies names, images,
prices, activation, and variant stock. Cart stores the product and variant IDs
as references across that boundary. Its database foreign key connects items to
their owning carts. Unique indexes enforce one cart per user and one item per
product within that cart. SQL Server rowversion protects cart updates, including
item changes, when requests overlap.

## Routes

Send the bearer access token from Auth. Every operation scopes its lookup to the
token's subject.

| Method | Route | Request |
| --- | --- | --- |
| GET | `/api/cart` | Returns the current cart, its items, and total |
| POST | `/api/cart/items` | `productId`, positive `quantity`, optional `variantId` |
| PUT | `/api/cart/items/{itemId}` | Positive `quantity` |
| DELETE | `/api/cart/items/{itemId}` | Removes the selected item |
| DELETE | `/api/cart/items` | Clears the current cart |

Mutations return `200 OK` with `cartId` and `itemId`. Clear returns a null item ID.
Before the first successful add, GET returns a null cart ID, empty items, and a
zero total. Clearing an absent cart returns a receipt with both IDs null.

A product with no variants is sold directly using its discount price when present
and its base price otherwise. When exactly one variant is active and in stock, the
API selects it automatically. With multiple purchasable variants, supply
`variantId`. Adding the same product again updates its existing line. To switch
variants, remove that line and add the product with the new variant. Variant
price overrides take precedence over product prices. Add and update revalidate
the full line quantity against current Catalog stock.

GET prices each item from the current Catalog offer when present and uses the last
accepted price if the offer has disappeared. It keeps unavailable lines visible
with `isAvailable: false` so customers can remove them. The total is the sum of
every displayed line subtotal. Cart changes leave Catalog stock available for
other customers until purchase.

Invalid input returns `400`. Missing products, variants, or owner-scoped items
return `404`. Unavailable stock or products, a conflicting variant, and concurrent
cart changes return `409`. Authorization uses the shared `401` and `403` responses.

## Database setup

Cart uses `ConnectionStrings:Catalog` with the `cart` schema and
`dbo.__CartMigrationsHistory`. Normal host startup leaves migrations to explicit
deployment commands. With the host configured for Development, apply Cart from
the solution root.

```powershell
dotnet run --project NorthStarRebuilt --launch-profile http -- --initialize-cart
```

For an explicit deployment target, set `ConnectionStrings__Catalog` with the
deployment connection and apply the Cart context through EF tooling.

```powershell
dotnet restore NorthStar.Infrastructure.Cart
dotnet ef database update --project NorthStar.Infrastructure.Cart --startup-project NorthStar.Infrastructure.Cart --context CartDbContext
```

Apply the Catalog and Auth migrations through their existing workflows. See
[Catalog infrastructure](../NorthStar.Infrastructure.Catalog/README.md) and
[Auth infrastructure](../NorthStar.Infrastructure.Auth/README.md).

## Verification

```powershell
dotnet test NorthStarRebuilt.slnx --configuration Release
dotnet build NorthStarRebuilt.slnx --configuration Release --no-restore --warnaserror
```

SQL integration tests create disposable databases. Set
`NORTHSTAR_TEST_SQLSERVER` to a connection template for a test SQL Server instance
with create and drop permissions. When that variable is absent, SQL tests run if
the default LocalDB instance can be reached.
