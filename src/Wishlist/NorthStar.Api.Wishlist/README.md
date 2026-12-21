# Wishlist module

Wishlist lets an authenticated customer save products for later. Its MVC API
runs in the existing NorthStar host and uses the JWT subject for ownership.

## Module structure

| Project | Responsibility |
| --- | --- |
| `NorthStar.Domain.Wishlist` | `Wishlist` aggregate, typed wishlist ID, and child `WishlistItem` entities |
| `NorthStar.Application.Wishlist` | MediatR handlers, FluentValidation, DTOs, repository and unit-of-work contracts |
| `NorthStar.Persistence.Wishlist` | SQL Server context, entity configurations, paged reads, and writes |
| `NorthStar.Infrastructure.Wishlist` | EF Core migrations, design-time context factory, and persistence registration |
| `NorthStar.Api.Wishlist` | Authenticated MVC controller, request binding, and shared Problem Details |

The aggregate creates entries with UTC timestamps and guards uniqueness,
capacity, and item removal. Each entry is a child entity with its own identity.
Its product ID serves as the public key within the owner's wishlist. The first
successful add creates a wishlist. Clearing it keeps the wishlist identity.

Wishlist uses the Catalog-owned `ICartProductCatalog` contract for product
existence and one batch lookup per nonempty page. Catalog supplies the current
name, image, and purchase availability data. Wishlist stores product IDs and
timestamps. Its production project references point to Catalog Application and
the shared application and API projects. Cart remains a separate module.
Moving a saved product to Cart would require an approved Cart contract and
rules for handling a partial failure.

## API

All routes require a bearer access token. The JWT subject determines the
customer for every request.

| Method | Route | Behavior |
| --- | --- | --- |
| GET | `/api/wishlist` | List saved products, ordered by date added |
| POST | `/api/wishlist/items` | Save the product in the JSON field `productId` |
| DELETE | `/api/wishlist/items/{productId}` | Remove the saved product |
| GET | `/api/wishlist/items/{productId}/exists` | Return `{ "exists": true }` or `{ "exists": false }` |
| DELETE | `/api/wishlist/items` | Clear the customer's saved products |

GET accepts `page` (default 1), `pageSize` (default 20, maximum 100), and
`descending` (default true). The response includes `id`, `items`, `page`,
`pageSize`, and `totalCount`. Each item includes `productId`, `addedAt`,
`productName`, `productImageUrl`, and `isAvailable`. An absent wishlist
returns a null ID and zero results.

An active product is available when Catalog has a purchasable offer. Inactive
products can be saved and appear as unavailable. If Catalog deletes a product,
its saved entry keeps its ID and date, returns null product details, and
remains removable. The membership endpoint checks whether the product is saved.

Successful mutations return `200 OK` with `wishlistId` and `productId`. Clear has
a null product ID and succeeds even for an absent wishlist. Invalid request data
returns `400`. Missing Catalog products and missing owner-scoped entries return
`404`. Duplicates, capacity limits, and concurrent write conflicts return
`409`. The shared handler returns generic `500` Problem Details for unexpected
Catalog or database failures.

The `Wishlist:MaxItems` setting defaults to 500 and accepts positive integers.
Set `Wishlist__MaxItems` to configure it through the environment. Lowering the
capacity preserves existing saves and blocks new adds until the count is below
the configured limit.

## Database

Wishlist uses `ConnectionStrings:Catalog` for the shared SQL Server database.
Its context owns `wishlist.Wishlists`, `wishlist.WishlistItems`, and the
`dbo.__WishlistMigrationsHistory` migration history. A unique customer index
and a unique `(WishlistId, ProductId)` index protect against races. Rowversion
covers aggregate writes, including child changes. The item-to-wishlist
relationship cascades on delete. Customer and product IDs are logical
references across module boundaries.

Apply `InitialWishlist` in Development from the solution root.

```powershell
dotnet run --project NorthStarRebuilt --launch-profile http -- --initialize-wishlist
```

For an explicit deployment target, set `ConnectionStrings__Catalog` and use the
Wishlist EF context.

```powershell
dotnet restore NorthStar.Infrastructure.Wishlist
dotnet ef database update --project NorthStar.Infrastructure.Wishlist --startup-project NorthStar.Infrastructure.Wishlist --context WishlistDbContext
```

## Verification

```powershell
dotnet test NorthStar.Domain.Wishlist.Tests --configuration Release
dotnet test NorthStar.Application.Wishlist.Tests --configuration Release
dotnet test NorthStar.Integration.Wishlist.Tests --configuration Release
```

The integration suite uses the real host and Catalog and creates disposable
SQL Server databases for persistence and migration checks. Set
`NORTHSTAR_TEST_SQLSERVER` to a connection template for a test instance with
database create and drop permissions. When that setting is absent, the fixture
uses the default LocalDB instance when available.
