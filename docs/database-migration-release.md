# Database Migration Release Engineering (9 EF Core DbContexts)

## 1. Architecture & Strict Execution Order

NorthStarRebuilt is a Modular Monolith backed by **9 isolated EF Core `DbContext`s** sharing a single SQL Server 2025 database (`Catalog`) with module-scoped schemas and migration history tables.

Migration scripts **must** be applied in the exact canonical order below (matching `scripts/ci/validate-ef-migrations.sh` and `docker-entrypoint.sh`):

| Order | Artifact Filename | Module | DbContext | Migration Project |
| :-: | :--- | :--- | :--- | :--- |
| 1 | `01-Logging-LoggingDbContext.sql` | Logging | `LoggingDbContext` | `src/Host/NorthStarRebuilt` |
| 2 | `02-Auth-AuthDbContext.sql` | Auth | `AuthDbContext` | `src/Auth/NorthStar.Infrastructure.Auth` |
| 3 | `03-Audit-AuditDbContext.sql` | Audit | `AuditDbContext` | `src/Admin/NorthStar.Infrastructure.Admin` |
| 4 | `04-Catalog-CatalogDbContext.sql` | Catalog | `CatalogDbContext` | `src/Catalog/NorthStar.Infrastructure.Catalog` |
| 5 | `05-Cart-CartDbContext.sql` | Cart | `CartDbContext` | `src/Cart/NorthStar.Infrastructure.Cart` |
| 6 | `06-Wishlist-WishlistDbContext.sql` | Wishlist | `WishlistDbContext` | `src/Wishlist/NorthStar.Infrastructure.Wishlist` |
| 7 | `07-Inventory-InventoryDbContext.sql` | Inventory | `InventoryDbContext` | `src/Inventory/NorthStar.Infrastructure.Inventory` |
| 8 | `08-Orders-OrdersDbContext.sql` | Orders | `OrdersDbContext` | `src/Orders/NorthStar.Infrastructure.Orders` |
| 9 | `09-Payments-PaymentsDbContext.sql` | Payments | `PaymentsDbContext` | `src/Payments/NorthStar.Infrastructure.Payments` |

## 2. Generation, Validation & Packaging

Both CI (`.github/workflows/ci.yml` `ef-migrations` job) and Release (`.github/workflows/release.yml` `package-migrations` job) invoke `scripts/ci/validate-ef-migrations.sh` using the pinned local tool manifest (`.config/dotnet-tools.json`, `dotnet-ef` `10.0.14`):

1. **Model Drift Detection**: Runs `dotnet ef migrations has-pending-model-changes` across all 9 contexts. Any entity/configuration change lacking a committed migration fails the pipeline immediately.
2. **Idempotent SQL Generation**: Runs `dotnet ef migrations script --idempotent` for all 9 contexts, producing scripts guarded by `IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = ...)`.
3. **SQL Verification**: Verifies each generated `.sql` file is non-empty and contains `__EFMigrationsHistory` idempotency guards. In CI (`mode=all`), migrations are also executed twice against a fresh disposable SQL Server 2025 container (fresh apply + idempotent re-run).
4. **Integrity & Traceability**:
   - Generates and verifies `checksums.sha256` covering all 9 `.sql` scripts.
   - Generates `migrations-manifest.json` binding the 9 scripts to the exact `RELEASE_VERSION` and 40-char `GITHUB_SHA`.
   - Packages `ef-migrations-<version>.tar.gz` into the unified GitHub Release bundle and records every script's SHA-256 and byte size in `release-manifest.json`.

## 3. Production Execution Boundary (Pre-CD Contract)

- **No Runtime Auto-Migration in Production**: `docker-entrypoint.sh` and `HostCommand.cs` strictly restrict `--initialize-*` auto-migrations to `ASPNETCORE_ENVIRONMENT=Development`. Production API containers must **never** hold DDL (`db_owner` / `ALTER TABLE`) privileges at runtime.
- **Independent Inspection**: DBAs and CD pipelines can download `ef-migrations-<version>.tar.gz` directly from the GitHub Release, verify `sha256sum -c checksums.sha256`, inspect every DDL statement, and execute scripts in order (`01` through `09`) using a dedicated migration credential before rolling out the new container digest.

## 4. Expand / Contract & Rollback Policy

**Never use automatic EF Core `Down()` migrations as a production rollback mechanism.** Destructive down-migrations (`DROP COLUMN`, `DROP TABLE`) cause irreversible data loss and fail under live traffic.

Instead, all schema changes must follow the **Expand / Contract** pattern:

1. **Expand (Release N)**:
   - Add new nullable columns, new tables, or new indexes.
   - Deploy application version `N` (which can read/write both old and new shapes).
   - Because the schema is backward-compatible, rolling back the application container from digest `N` to digest `N-1` requires **zero** database rollback.
2. **Migrate / Backfill (Between N and N+1)**:
   - Backfill data idempotently and verify consistency.
3. **Contract (Release N+1)**:
   - Once release `N` is stable and rollback to `N-1` is no longer needed, drop obsolete columns/tables in a subsequent release.

## 5. Failure Scenarios & Recovery

| Failure Scenario | Cause | Recovery |
| :--- | :--- | :--- |
| `has-pending-model-changes` fails | EF entity or `IEntityTypeConfiguration` edited without adding a migration | Run `dotnet ef migrations add <Name> --context <Ctx> --project <MigrationProj> --startup-project src/Host/NorthStarRebuilt` and commit. |
| `checksums.sha256` verification fails | Artifact tampered with or corrupted in transit | Halt deployment immediately; re-download from the verified GitHub Release and re-verify against `release-checksums.sha256`. |
| Migration fails mid-rollout on script `06` | Lock timeout or unexpected data constraint in target DB | Because scripts are idempotent and transactional per batch, fix the blocking condition and re-run from `06` onward (or re-run `01..09`; already-applied migrations are no-ops). |
