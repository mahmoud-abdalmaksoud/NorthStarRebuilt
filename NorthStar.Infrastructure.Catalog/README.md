# Catalog infrastructure

This .NET 10 project composes Catalog persistence and owns SQL Server migrations,
design-time context creation, configuration validation and database readiness.
It references Persistence; Persistence and Application do not reference Infrastructure.
Domain classes, mappings, repositories and the unit of work stay in their existing projects.

## Runtime registration

```csharp
using NorthStar.Application.Catalog;
using NorthStar.Infrastructure.Catalog;

builder.Services.AddCatalogApplication();
builder.Services.AddCatalogInfrastructure(builder.Configuration);
```

`AddCatalogInfrastructure` replaces the host's direct `AddCatalogPersistence` call.
It registers the same scoped context and persistence ports, selects this assembly
for migrations, and registers the `catalog-database` health check with the `ready`
tag and a five-second timeout. It validates `ConnectionStrings:Catalog` for SQL
Server syntax, server and database without connecting. Validation errors do not
echo configuration values. Normal host startup does not create, baseline or migrate databases.

The host uses standard configuration providers, including user secrets and
`ConnectionStrings__Catalog`. The standalone `CatalogDbContextFactory` reads
environment variables only and requires `ConnectionStrings__Catalog`. It shares
runtime validation and migration assembly configuration. It does not start the
web host or read its launch profiles, appsettings files or user secrets.
Keep credentials out of command-line arguments and committed configuration.

## Migration tooling and deployment

Run commands from the solution directory (`NorthStarRebuilt`). The local tool
manifest pins `dotnet-ef` to **10.0.14**, matching EF Core in the repository.

```powershell
dotnet tool restore
# Windows authentication example; use your environment's secret provider for credentials.
$env:ConnectionStrings__Catalog = 'Server=YOUR_SERVER;Database=YOUR_CATALOG;Integrated Security=True;TrustServerCertificate=True'

# Generate a deployment artifact without connecting or changing a database.
dotnet ef migrations script --idempotent --project NorthStar.Infrastructure.Catalog --startup-project NorthStar.Infrastructure.Catalog --output artifacts/catalog-migrations.sql

# Explicitly apply migrations when deploying/developing.
dotnet ef database update --project NorthStar.Infrastructure.Catalog --startup-project NorthStar.Infrastructure.Catalog
```

Review the generated SQL and target before deployment. A deployment job can run
the reviewed SQL with a schema-management identity; the running API does not need
DDL permissions. Idempotent SQL uses migration history to decide what to apply;
it does not infer whether an existing schema matches.

For a fresh development database, the existing host command now applies migrations:

```powershell
dotnet run --project NorthStarRebuilt --launch-profile http -- --initialize-catalog
```

This command is Development-only, applies pending migrations and exits without
seeding rows. It uses host configuration, unlike the standalone EF factory.
Existing databases without migration history require adoption below.
The [clothing seed](../scripts/README.md) runs separately through HTTP.

To add a future model change:

```powershell
dotnet ef migrations add DescribeChange --project NorthStar.Infrastructure.Catalog --startup-project NorthStar.Infrastructure.Catalog
dotnet ef migrations has-pending-model-changes --project NorthStar.Infrastructure.Catalog --startup-project NorthStar.Infrastructure.Catalog
```

Commit the migration, designer and snapshot together. Inspect `Up`/`Down` and test
against SQL Server before generating deployment SQL. Downgrading the initial
migration to `0` drops catalog tables and data; it is not a baseline procedure.

## Adopting an existing database

The initial migration, `20261116112719_InitialCatalog`, creates the current seven
catalog tables on a fresh database. Databases created with `EnsureCreated` have
tables but no migration history. Applying the initial migration to them fails;
startup and health probes never automatically mark it applied.

1. Back up the database and verify a restore. Identify the actual target and stop
   schema-changing jobs while reviewing and recording the baseline.
2. Generate initial SQL with `dotnet ef migrations script 0 20261116112719_InitialCatalog`
   and the project/startup-project arguments above. A dummy connection target is
   sufficient for generation, which does not open a connection.
3. Compare the existing schema to that SQL, preferably on a restored copy. Verify
   every column's type, length, precision and nullability, primary/alternate keys,
   indexes, check constraints, foreign keys and delete actions. Include
   `Products.IsDeleted`, `DeletedAt`, `DeletedBy`, `RowVersion` and `IX_Products_Name`.
   Table names and row counts alone do not establish equivalence. Preserve data;
   do not drop and recreate tables.
4. If any definition differs, stop. Prepare a separately reviewed, data-preserving
   upgrade for that actual schema, test it on a restored copy and repeat the
   comparison. This delivery does not supply a generic upgrade for older schemas.
5. **Only after exact schema equivalence is established**, create the history table
   if absent and record just the initial migration using the history-table DDL
   and final history `INSERT` from the generated initial SQL. Review that
   history-only script in a transaction; exclude all catalog table/index/constraint
   creation statements. Do not overwrite existing or unfamiliar migration history.
   Record ID `20261116112719_InitialCatalog` and product version `10.0.14`.
6. Confirm `dotnet ef migrations list` reports the migration as applied, then apply
   subsequent migrations explicitly. Verify readiness and representative catalog
   queries/commands on the restored copy before the real rollout.

SQL tests exercise history-only adoption of a database freshly created from the
exact current EF model and verify that product data survives. Those tests do not
certify the schema of an arbitrary existing database.

## Health endpoints

The host maps the standard ASP.NET Core health middleware:

| Endpoint | Success condition | HTTP response |
| --- | --- | --- |
| `GET /health/live` | Host responds; no SQL check runs | `200 Healthy` |
| `GET /health/ready` | SQL opens and applied catalog migration IDs exactly match this application's known migrations | `200 Healthy` or `503 Unhealthy` |

Responses are plain text status only. Failure details stay in server-side health
logs. Readiness rejects missing history, pending migrations, unknown migration
IDs and unavailable SQL. It runs read-only queries and rechecks on each request,
so readiness recovers after an explicit migration without restarting the host.
Migration history is a deployment check, not a full schema-drift scan or proof of
catalog table permissions. Routes use the host's listener; their network exposure
can be constrained by deployment configuration.

## Validation

```powershell
dotnet test NorthStarRebuilt.slnx --configuration Release
dotnet build NorthStarRebuilt.slnx --configuration Release --no-restore --warnaserror
```

Infrastructure tests check configuration, scoped composition, migration discovery,
snapshot consistency, generated SQL, readiness and SQL migration round trips,
adoption and rollback. API tests verify status-only responses and readiness
recovery. SQL tests create and drop only isolated `NorthStarCatalogTests_<GUID>`
databases using LocalDB or `NORTHSTAR_TEST_SQLSERVER`; see
[SQL testing](../NorthStar.Persistence.Catalog/README.md#tests).
They never migrate the configured application database.

Implementation references: [EF Core separate migrations projects](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/projects)
and [ASP.NET Core 10 health checks](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/health-checks?view=aspnetcore-10.0).
