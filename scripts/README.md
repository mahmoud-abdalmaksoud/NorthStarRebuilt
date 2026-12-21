# Local clothing catalog

The development database is `NorthStarClothingDev` on SQL Server LocalDB
`(localdb)\TestDB`, using Windows authentication. The connection is configured in
`src/Host/NorthStarRebuilt/appsettings.Development.json`; environment variables and user
secrets can override it. Existing databases are preserved.

From the repository root, initialize the fresh Catalog database:

```powershell
sqllocaldb start TestDB
dotnet run --project src/Host/NorthStarRebuilt -- --initialize-catalog
```

If `TestDB` is not installed on another machine, first run `sqllocaldb create TestDB`.
Initialization applies EF Core migrations in Development only, then exits without
inserting sample rows. Existing databases created with `EnsureCreated` require
explicit adoption first; see the [Infrastructure adoption guide](../src/Catalog/NorthStar.Infrastructure.Catalog/README.md#adopting-an-existing-database).
Normal API startup leaves the schema unchanged.

Apply the Auth migrations and provision an administrator on the same local
database. Set the development JWT signing key, then start the API.
[Authentication setup](../src/Auth/NorthStar.Infrastructure.Auth/README.md)

```powershell
dotnet run --project src/Host/NorthStarRebuilt --launch-profile http
```

Sign in as that administrator with `POST /api/auth/login` in Swagger. Set
`NORTHSTAR_CATALOG_ADMIN_TOKEN` in the seed terminal to the returned access token,
then seed through HTTP:

```powershell
./scripts/Seed-ClothingCatalog.ps1
# Optionally also check every distinct external photo URL:
./scripts/Seed-ClothingCatalog.ps1 -VerifyImageUrls
```

The API defaults to `http://localhost:5212`; use `-BaseUri` for another local port.
Swagger is available at `http://localhost:5212/swagger`.

| Table | Rows |
| --- | ---: |
| Products | 100 |
| ProductReviews | 300 |
| Brands | 10 |
| Categories | 10 |
| ProductVariants | 600 |
| ProductImages | 200 |
| ProductVariantImages | 600 |

The mixed men's, women's, and unisex catalog uses fictional brands, three sizes
and two colours per product, varied stock including sold-out variants, featured
products, discounts, and occasional variant price overrides. All products are
active. Review counts vary from one to five per product, with ratings from one to
five and synthetic author IDs prefixed `seed-clothing-reviewer-`.

All amounts represent **EGP**. The current schema stores decimal prices without a
currency column; this convention is also stated in each product description.
Comments and reviewer IDs are fictional demonstration data. Images are representative
public demo photos, shared across products; they do not depict the fictional brands
or necessarily match every variant's colour. Sources:
[Fake Store API image repository](https://github.com/keikaavousi/fake-store-api/tree/master/public/img)
and [DummyJSON clothing products](https://dummyjson.com/products).

Every sample row is created through catalog HTTP endpoints. Stable product/variant
SKUs, lookup names, image URLs, and synthetic author IDs allow reruns to resume
partial seeds and skip existing rows. Every product mutation supplies the latest
quoted `If-Match` version. A local mutex prevents simultaneous copies of this seed.
The seed refuses unrelated or deleted products, unexpected child rows, and edited
synthetic reviews instead of deleting or overwriting them. Run it against its
dedicated database before adding your own catalog data.

The final HTTP verification checks all seven counts, exactly one primary image per
product, and persisted review counts/averages. A completed rerun reports
`HttpMutations: 0`. No SQL INSERTs or direct DbContext sample writes are used.

New write routes:

| Method | Route | Body |
| --- | --- | --- |
| POST | `/api/catalog/admin/brands` | `{ "name": "Nile Thread" }` |
| POST | `/api/catalog/admin/categories` | `{ "name": "T-Shirts" }` |
| POST | `/api/catalog/admin/products/{id}/reviews` | `{ "userId": "seed-demo", "rating": 5, "comment": "Comfortable fit." }` |

Lookup creation returns `201` and the created lookup. Category creation makes a
root category. Review creation requires `If-Match`, returns the product mutation
receipt and updated ETag, and recalculates the domain's stored average rating.
