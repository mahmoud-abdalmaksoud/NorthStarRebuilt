# NorthStarRebuilt — SQL Server & Elasticsearch Data Consistency Architecture Audit

> **Audit Scope & Grounding**
> This audit evaluates the actual implementation in the `NorthStarRebuilt` repository. Every file path, class name, method name, transaction boundary, and failure behavior labeled as **Current Implementation** is directly verified from source code. Proposed designs (Transactional Outbox, Reconciliation, External Versioning, and Testing/Observability enhancements) are explicitly separated as **Recommended Target Architecture**.

---

## Table of Contents

1. [Executive Summary](#1-executive-summary)
2. [Current Architecture Overview](#2-current-architecture-overview)
3. [Complete Synchronization Lifecycle (14 Scenarios)](#3-complete-synchronization-lifecycle-14-scenarios)
4. [SQL Transaction and Elasticsearch Interaction](#4-sql-transaction-and-elasticsearch-interaction)
5. [Current Consistency Guarantees](#5-current-consistency-guarantees)
6. [Detailed Failure Scenario Analysis](#6-detailed-failure-scenario-analysis)
7. [Identified Architectural Weaknesses](#7-identified-architectural-weaknesses)
8. [Transactional Outbox Assessment & Design](#8-transactional-outbox-assessment--design)
9. [Recommended Target Architecture & Comparison](#9-recommended-target-architecture--comparison)
10. [Full Reindex Consistency Strategy](#10-full-reindex-consistency-strategy)
11. [Reconciliation Strategy](#11-reconciliation-strategy)
12. [Automated Testing Strategy](#12-automated-testing-strategy)
13. [Monitoring and Observability](#13-monitoring-and-observability)
14. [Prioritized Implementation Roadmap (P0–P3)](#14-prioritized-implementation-roadmap-p0p3)
15. [Final Architectural Recommendations](#15-final-architectural-recommendations)
16. [Technical Glossary](#16-technical-glossary)
17. [Complete Source Code Reference](#17-complete-source-code-reference)

---

## 1. Executive Summary

**Can NorthStarRebuilt guarantee today that Elasticsearch never remains permanently inconsistent with SQL Server?**

**No.** Today, NorthStarRebuilt uses a **synchronous, best-effort post-commit synchronization** model (`ProductCommandExecutor.SyncSearchSafelyAsync`) paired with a **manual/startup full reindex** (`ElasticsearchProductIndexer.ReindexAllAsync`). While this works on the happy path and degrades gracefully to SQL Server on read failures, **any transient Elasticsearch outage, network timeout, process crash after SQL commit, category rename, or concurrent update during a full reindex can leave Elasticsearch permanently stale** until a manual full reindex is executed.

Notably, the sibling modules **`Inventory`, `Orders`, and `Payments` already implement a SQL Server Transactional Outbox** using `WITH (UPDLOCK, READPAST, ROWLOCK)` (`InventoryOutboxProcessor`, `OrdersOutboxProcessor`, `PaymentsOutboxWorker`), whereas **`Catalog` does not**. Adopting the same Transactional Outbox pattern in `Catalog`—paired with Elasticsearch external versioning (or SQL `RowVersion` / monotonic version checks), category/brand fan-out sync, and periodic incremental reconciliation—will eliminate silent data loss and make the Catalog search projection self-healing.

---

## 2. Current Architecture Overview

* **System of Record:** SQL Server (`CatalogDbContext` in `NorthStar.Persistence.Catalog`).
* **Search Projection:** Elasticsearch `8.17.4` (`northstar-products` alias) via `Elastic.Clients.Elasticsearch` `8.17.4` in `NorthStar.Infrastructure.Catalog`.
* **Caching Layer:** HybridCache / Redis (`ICatalogCacheInvalidator`, `BrowseProducts : ICacheableQuery` with 2-minute distributed / 30-second local TTL for pages `1..20`, plus HTTP `[ResponseCache]`).
* **Write Path:** `AdminProductsController` -> MediatR Command -> `ProductCommandExecutor` -> `CatalogUnitOfWork` (SQL Server transaction) -> `SyncSearchSafelyAsync` -> `ElasticsearchProductSynchronizer` -> `CatalogCacheInvalidator`.
* **Read Path:**
  * Public Browse (`GET /api/catalog/products`) & Autocomplete (`GET /api/catalog/products/autocomplete`) -> `ElasticsearchProductSearchService` (primary when `Elasticsearch:Enabled = true`) -> `IProductReadRepository.ListAsync` (SQL fallback on `null` or exception).
  * Admin List (`GET /api/catalog/admin/products`) & Product Details (`GET /api/catalog/products/{id}`) -> SQL Server directly.

---

## 3. Complete Synchronization Lifecycle (14 Scenarios)

| # | Scenario | Trigger / Controller / Handler | SQL Commit vs. ES Update | Sync Type | ES Down / Failure Behavior | Retried? | Permanent Loss / Stale Risk? | How Consistency Is Restored Today |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **1** | **Product Creation** | `AdminProductsController.Create` -> `CreateProductHandler` -> `ProductCommandExecutor.CreateAsync` | SQL commits first (`CatalogUnitOfWork.CommitAsync`), then `SyncSearchSafelyAsync` calls `SyncProductAsync` | Synchronous, post-commit | Exception caught & logged as `Warning`; API returns `201 Created` | **No** | **Yes** — product missing from ES | Manual `POST /api/catalog/admin/products/reindex` or `--reindex-products` |
| **2** | **Product Updates** | `AdminProductsController.Update` -> `UpdateProductHandler` -> `ProductCommandExecutor.ApplyAsync` | SQL commits first, then `SyncProductAsync` (`IndexAsync` full replace) | Synchronous, post-commit | Exception caught & logged as `Warning`; API returns `200 OK` | **No** | **Yes** — ES serves old fields | Manual full reindex or another product edit |
| **3** | **Product Deletion (Soft)** | `AdminProductsController.Delete` -> `SoftDeleteProductHandler` -> `ProductCommandExecutor.ApplyAsync` | SQL commits `IsDeleted = true`, then `SyncProductAsync` -> `GetActiveByIdAsync` returns `null` -> `DeleteProductAsync` | Synchronous, post-commit | Exception caught & logged as `Warning`; API returns `200 OK` | **No** | **Yes** — deleted product remains searchable in ES | Manual full reindex |
| **4** | **Activation / Deactivation** | `AdminProductsController.Status` -> `ActivateProductHandler` / `DeactivateProductHandler` -> `ProductCommandExecutor.ApplyAsync` | SQL commits `IsActive`, then `SyncProductAsync` upserts (if active) or deletes (if inactive) | Synchronous, post-commit | Exception caught & logged as `Warning`; API returns `200 OK` | **No** | **Yes** — deactivated product stays in ES, or activated product missing | Manual full reindex |
| **5** | **Product Price Changes** | `UpdateProductHandler` (same as #2) | SQL commits `BasePrice`/`DiscountPrice`, then `SyncProductAsync` | Synchronous, post-commit | Exception caught & logged as `Warning` | **No** | **Yes** — ES shows stale price | Manual full reindex |
| **6** | **Inventory & Stock Changes** | Catalog `ReduceVariantStockHandler` / `RestockVariantHandler` -> `ProductCommandExecutor.ApplyAsync`; OR Inventory module reservations | Catalog commands: post-commit `SyncProductAsync`. **Inventory module changes: NOT synced to ES** | Catalog: Sync post-commit. Inventory module: **None** | Catalog: logged & dropped. Inventory: never sent to ES | **No** | **Yes** — `isInStock` stale in ES (mitigated on Browse only if `IAuthoritativeStockReader.IsAuthoritativeEnabled` is `true`) | Manual full reindex (or `ProductsController.Browse` authoritative stock overlay) |
| **7** | **Product Variant Changes** | `AddVariant`, `UpdateVariant`, `RemoveVariant`, `SetVariantActive` -> `ProductCommandExecutor.ApplyAsync` | SQL commits, then `SyncProductAsync` recomputes `isInStock`, `Sizes`, `Colors` | Synchronous, post-commit | Exception caught & logged as `Warning` | **No** | **Yes** — stale `sizes`, `colors`, `isInStock` | Manual full reindex |
| **8** | **Brand Updates / Renaming** | `CreateBrand` exists (`CreateCatalogLookup.cs`); **no Brand rename/update endpoint exists** | N/A (create only) | None | N/A | N/A | If brand is renamed directly in DB, ES `brandName` is stale | Manual full reindex |
| **9** | **Category Updates / Renaming** | `CategoryAdminService.UpdateAsync` (`CategoryAdminService.cs`) | SQL `db.SaveChangesAsync` + `_cacheInvalidator.InvalidateCategoriesAsync`. **Does NOT call `IProductSearchSynchronizer`** | **Not synced to ES** | N/A (never attempts ES update) | **No** | **Yes (Guaranteed)** — all products in that category keep old `categoryName` in ES | Manual full reindex |
| **10** | **Product Image Changes** | `AddProductImage`, `UpdateProductImage`, `RemoveProductImage`, `SetPrimaryProductImage`, `AssignVariantImage`, `RemoveVariantImage` -> `ProductCommandExecutor.ApplyAsync` | SQL commits, then `SyncProductAsync` recomputes `MainImageUrl` | Synchronous, post-commit | Exception caught & logged as `Warning` | **No** | **Yes** — stale `mainImageUrl` in ES | Manual full reindex |
| **11** | **Bulk Product Updates** | **Not implemented** in `AdminProductsController` | N/A | N/A | N/A | N/A | N/A | N/A |
| **12** | **Full ES Reindexing** | `AdminProductsController.Reindex` / `HostCommand` (`--reindex-products`) -> `ElasticsearchProductIndexer.ReindexAllAsync` | Reads `GetAllActiveAsync` (no snapshot tx), bulk-indexes batches of 200 to new index, swaps alias, deletes old index | Synchronous to caller | Throws `InvalidOperationException` before alias swap; old index stays live | **No** | **Yes** — concurrent writes during reindex can be missed in new index | Re-run full reindex |
| **13** | **App Startup / Initialization** | `ElasticsearchStartupHostedService.StartAsync` | Checks `ExistsAliasAsync` and `CountAsync`; runs `ReindexAllAsync` only if alias missing or count == 0 | Async during host startup | Exception caught & logged as `Warning`; host starts with SQL fallback | **No** | **Yes** — if ES was down at startup, no background retry occurs later | Restart app or manual reindex |
| **14** | **ES Recovery After Downtime** | None | No automatic catch-up mechanism exists | None | N/A | **No** | **Yes** — all SQL writes during ES downtime are permanently missing from ES | Manual full reindex |

---

## 4. SQL Transaction and Elasticsearch Interaction

### Transaction Boundaries (`CatalogUnitOfWork`)

In [CatalogUnitOfWork.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/Application/CatalogUnitOfWork.cs#L12-L58):
* `BeginAsync`: Clears EF change tracker and calls `context.Database.BeginTransactionAsync(cancellationToken)` (default SQL Server `READ COMMITTED` isolation level).
* `CommitAsync`: Calls `await context.SaveChangesAsync(cancellationToken)` followed by `await transaction.CommitAsync(cancellationToken)`. Optimistic concurrency (`RowVersion`) is checked both in `ProductCommandExecutor.ApplyAsync` (byte comparison before mutation) and by EF Core (`DbUpdateConcurrencyException`).
* **Post-Commit Sync:** In [ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L41-L43), `SyncSearchSafelyAsync` runs **strictly after** `unitOfWork.CommitAsync` and **before** `_cacheInvalidator.InvalidateProductAsync`.

### Critical Failure Scenario Analysis

> **Scenario:** (1) Product updated in SQL Server -> (2) SQL transaction commits -> (3) Elasticsearch synchronization fails -> (4) API returns `200 OK` -> (5) Elasticsearch continues serving old product data.

* **Verified Behavior:** `ProductCommandExecutor.SyncSearchSafelyAsync` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L109-L120)) catches any `Exception` (except `OperationCanceledException`), logs a `Warning`, and returns normally. Furthermore, `ElasticsearchProductSynchronizer.SyncProductAsync` ([ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs#L43-L50)) does not even throw when `!response.IsValidResponse` (e.g., HTTP `429` or `500`)—it only logs a `Warning`.
* **Can the current architecture recover automatically?** **No.** Neither an outbox table, retry policy, nor background reconciliation worker exists for Catalog search. Manual intervention (`POST /api/catalog/admin/products/reindex`) or another mutation on the same product is required.
* **Concurrent Modifications & Out-of-Order Sync:** If Request A and Request B update the same product sequentially in SQL, Request A's `SyncProductAsync` could be delayed by network/GC and execute `client.IndexAsync` *after* Request B's `SyncProductAsync`. Because `ElasticsearchProductSynchronizer` does not pass any version (`VersionType.External` / `if_seq_no`), Request A can overwrite Request B's newer document in Elasticsearch with older data (or older `GetActiveByIdAsync` snapshot).

---

## 5. Current Consistency Guarantees

| Guarantee | Technical Meaning | Supported Today? | Source-Code Evidence & Limitations | Recommended Implementation |
| :--- | :--- | :--- | :--- | :--- |
| **Eventual Consistency** | Given no new writes, ES eventually converges to SQL Server state automatically. | **No** | `SyncSearchSafelyAsync` swallows failures; `CategoryAdminService.UpdateAsync` never syncs ES. Convergence requires manual reindex. | Transactional Outbox + Background Worker + Periodic Reconciliation |
| **Strong Consistency** | Reads immediately reflect all committed writes across SQL & ES. | **No** | SQL commits before ES is updated; Redis `ProductListing` cache (2m TTL) & HTTP `ResponseCache` (60s) also serve cached responses. | Not required for search; use Read-After-Write where needed or accept bounded eventual consistency |
| **Read-After-Write Consistency** | A writer immediately sees their own committed write in search. | **Partial (Happy Path Only)** | `ElasticsearchProductSynchronizer` uses `Refresh.WaitFor`, and `ProductCommandExecutor` invalidates cache afterward—**but** fails silently if ES errors, and HTTP `ResponseCache` on `ProductsController` may still serve cached responses to clients. | Keep `Refresh.WaitFor` for admin sync or accept eventual consistency; bypass/vary cache if needed |
| **Atomicity (SQL + ES)** | Either both SQL and ES commit, or neither does. | **No** | Two separate systems without 2PC; SQL commits independently of ES. | Transactional Outbox (atomicity between business data and outbox event in SQL) |
| **At-Least-Once Delivery** | Every SQL mutation is guaranteed to be delivered to ES at least once. | **No** | Process crash after SQL commit or ES failure drops the sync permanently. | Transactional Outbox with `UPDLOCK, READPAST` worker |
| **At-Most-Once Delivery** | Each sync is attempted at most once (may be lost, never retried). | **Yes** | `SyncSearchSafelyAsync` attempts `SyncProductAsync` once and never retries. | Upgrade to At-Least-Once + Idempotent consumer |
| **Exactly-Once Processing** | Each update is applied to ES once without duplicates or loss. | **No** | No deduplication or outbox. | At-Least-Once Outbox + Idempotent ES indexing with external versioning |
| **Idempotent Synchronization** | Re-applying the same sync produces the same ES state. | **Partial** | `IndexAsync` by `productId` and `DeleteAsync` (ignoring `404`) are idempotent **only if** executed in order; out-of-order execution can regress state. | Use SQL `RowVersion` (converted to `long` or monotonic `SearchVersion`) with ES `version_type=external` |
| **Automatic Failure Recovery** | System self-heals after ES outage or crash without manual action. | **No** | `ElasticsearchStartupHostedService` only indexes if alias is missing or empty; no runtime retry/reconciliation exists. | Outbox Worker + Periodic Reconciliation Service |

---

## 6. Detailed Failure Scenario Analysis

| Scenario | Failure Sequence | Current System Behavior | Consistency Impact | Recovery Mechanism | Severity | Recommended Solution |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **1. ES Unavailable** | ES down -> Admin creates/updates product | SQL commits; `SyncSearchSafelyAsync` catches exception, logs warning, returns `200`/`201`. Reads fall back to SQL. | ES missing/stale product; SQL fallback hides it until ES comes back, at which point ES serves stale data! | Manual full reindex | **Critical** | Transactional Outbox (`catalog.OutboxMessages`) |
| **2. SQL Server Unavailable** | SQL down -> Browse/Autocomplete called | If ES is up & enabled, ES still serves searches! Writes fail at `BeginAsync`. | Read-only search continues from ES; `GetProduct` fails; `/health/ready` returns `503`. | Restore SQL Server | **Low** (Search) / **High** (Writes) | Existing SQL fallback & health checks behave well |
| **3. App Crashes After SQL Commit** | SQL commits -> Process killed (`SIGKILL`/OOM) before `SyncSearchSafelyAsync` finishes | Process terminates before ES `IndexAsync` completes. | Update permanently lost from ES. | Manual full reindex | **Critical** | Transactional Outbox committed in same SQL transaction |
| **4. App Restarts During Sync** | `SIGTERM` during `SyncProductAsync` | In-flight HTTP request aborted; `CancellationToken` cancels ES call. | Update permanently lost from ES. | Manual full reindex | **High** | Outbox persists pending work across restarts |
| **5. Network Timeout** | `RequestTimeoutSeconds` (3s in Dev, clamped 2..60s) exceeded | `ElasticsearchClient` throws timeout; `SyncSearchSafelyAsync` swallows it. | Update may or may not have reached ES; if not, lost permanently. | Manual full reindex | **High** | Outbox retries with exponential backoff |
| **6. ES Returns HTTP 429 or 500** | ES overloaded / circuit breaker tripped | `SyncProductAsync` checks `!response.IsValidResponse`, logs warning, does not throw or retry. | Update lost permanently. | Manual full reindex | **High** | Throw on transient 429/5xx inside Outbox processor to trigger retry |
| **7. Two Simultaneous Updates** | Update 1 & Update 2 hit SQL sequentially; Update 1's ES call is delayed past Update 2's | Both call `GetActiveByIdAsync` and `IndexAsync` without version check. | Older snapshot (Update 1) can overwrite newer document (Update 2) in ES. | Next edit or full reindex | **Medium** | Re-read latest state in Outbox worker + ES `version_type=external` |
| **8. Brand / Category Renamed** | `CategoryAdminService.UpdateAsync` renames category | SQL saves & invalidates Redis cache; ES is **never notified**. | All products in category have stale `categoryName` in ES. | Manual full reindex | **High** | Enqueue `CategoryChanged` outbox event -> fan-out sync affected `ProductId`s |
| **9. Full Reindex During Updates** | `ReindexAllAsync` reads `GetAllActiveAsync` -> Product X updated -> `ReindexAllAsync` swaps alias | New index has pre-update Product X; update went to old index; alias swap drops the update. | Update to Product X is lost! | Manual full reindex | **High** | Record high-watermark timestamp / Outbox catch-up after alias swap |
| **10. Redis Contains Stale Results** | ES sync fails OR `ResponseCache` active | `CatalogCacheInvalidator` runs after `SyncSearchSafelyAsync`; if ES failed, Redis caches pre-sync ES or SQL results for up to 2m. | Stale results served for up to 2 minutes (Redis) + 60s (HTTP cache). | TTL expiration | **Low** | Invalidate cache after Outbox sync or keep short TTL |
| **11. Product Deleted During Reindex** | `ReindexAllAsync` reads Product X -> Product X soft-deleted -> `DeleteProductAsync` deletes from old index -> Alias swaps to new index | New index still contains Product X! | **Deleted product reappears in search!** | Manual full reindex | **High** | Dual-write or Outbox replay from `reindexStartTime` before/after alias swap |
| **12. Duplicate Events Processed** | Same `ProductId` synced twice | `IndexAsync` overwrites by `Id`; `DeleteAsync` ignores `404`. | Safe **if** in order; unsafe if stale snapshot arrives late. | External versioning | **Low** | ES `version_type=external` using monotonic SQL version |

---

## 7. Identified Architectural Weaknesses

1. **Swallowed Sync Failures (`ProductCommandExecutor.SyncSearchSafelyAsync`):** Errors are logged at `Warning` level with no durable retry or dead-letter queue.
2. **Silent HTTP Error Handling (`ElasticsearchProductSynchronizer`):** Non-2xx responses (`429`, `500`, `400` mapping errors) only log a warning and do not throw.
3. **Missing Category/Brand Propagation (`CategoryAdminService.UpdateAsync`):** Category renames never trigger product re-indexing.
4. **Cross-Module Stock Drift:** `Inventory` module stock reservations/releases do not notify Catalog's Elasticsearch index (`isInStock`).
5. **Static `_indexEnsured` Flag (`ElasticsearchProductSynchronizer`):** Once `true`, index recreation is never re-checked if the index is dropped externally.
6. **Non-Atomic Full Reindex Snapshot (`ElasticsearchProductIndexer.ReindexAllAsync`):** Concurrent writes/deletes occurring between `GetAllActiveAsync` and `POST /_aliases` are lost or resurrected.
7. **Zero Automated Test Coverage for Elasticsearch:** All test factories (`CatalogApiFactory`, `AdminApiTestFactory`, etc.) set `Elasticsearch:Enabled = false`.

---

## 8. Transactional Outbox Assessment & Design

**Assessment:** **Strongly Recommended.** NorthStarRebuilt already uses the Transactional Outbox pattern in `Inventory`, `Orders`, and `Payments` (`[orders].[OutboxMessages]`, `[inventory].[OutboxMessages]`, `[payments].[OutboxMessages]`). Implementing it in `Catalog` aligns all modules on one proven architectural standard.

### A. SQL Transaction Integration
Inside `CatalogUnitOfWork` (for `ProductCommandExecutor` and `CategoryAdminService`), domain entity changes and the `CatalogOutboxMessage` row are added to `CatalogDbContext` and committed in the **same** `SaveChangesAsync` + `transaction.CommitAsync` call. `ProductCommandExecutor` no longer calls `ElasticsearchProductSynchronizer` inline on the HTTP request thread (or may optionally do a fast-path signal to wake the background worker).

### B. Outbox Table Design (`[catalog].[SearchOutboxMessages]`)

```sql
CREATE TABLE [catalog].[SearchOutboxMessages] (
    [EventId]       UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_SearchOutboxMessages] PRIMARY KEY NONCLUSTERED,
    [SequenceId]    BIGINT IDENTITY(1,1) NOT NULL, -- Clustered key for FIFO ordering & low page fragmentation
    [AggregateId]   UNIQUEIDENTIFIER NOT NULL,     -- ProductId, CategoryId, or BrandId
    [EventType]     NVARCHAR(64) NOT NULL,         -- e.g. 'ProductUpserted', 'ProductDeleted', 'CategoryUpdated'
    [Payload]       NVARCHAR(MAX) NOT NULL,        -- JSON: { "aggregateId": "...", "sourceVersion": 12345 }
    [CorrelationId] NVARCHAR(64) NULL,
    [Status]        TINYINT NOT NULL DEFAULT 0,    -- 0=Pending, 1=Processed, 2=DeadLettered
    [CreatedAt]     DATETIME2(7) NOT NULL,
    [ProcessedAt]   DATETIME2(7) NULL,
    [RetryCount]    INT NOT NULL DEFAULT 0,
    [NextRetryAt]   DATETIME2(7) NOT NULL,
    [LastError]     NVARCHAR(2000) NULL
);

CREATE CLUSTERED INDEX [IX_SearchOutboxMessages_SequenceId]
    ON [catalog].[SearchOutboxMessages] ([SequenceId]);

CREATE NONCLUSTERED INDEX [IX_SearchOutboxMessages_Pending]
    ON [catalog].[SearchOutboxMessages] ([NextRetryAt], [SequenceId])
    INCLUDE ([EventId], [AggregateId], [EventType], [RetryCount])
    WHERE [Status] = 0;
```

* **Retention:** A periodic cleanup job (matching `LogRetention` / `Audit` retention workers) deletes rows where `Status = 1 AND ProcessedAt < DATEADD(DAY, -7, SYSUTCDATETIME())` in batches of `1000`.

### C. Background Worker (`CatalogSearchOutboxWorker` & `CatalogSearchOutboxProcessor`)
Matching `OrdersOutboxProcessor.cs`:
1. **Claiming:** Uses SQL Server `SELECT TOP (@batchSize) ... FROM [catalog].[SearchOutboxMessages] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Status] = 0 AND [NextRetryAt] <= @utcNow ORDER BY [SequenceId] ASC` inside a short SQL transaction, or claims rows by setting a lease/status.
2. **Batch Processing:** Groups pending `ProductId`s in the batch, fetches latest state from `IProductSearchSource`, and sends a single `client.BulkAsync` call to Elasticsearch (much faster than N individual HTTP calls).
3. **Exponential Backoff & Dead-Lettering:** On failure, increments `RetryCount`, sets `NextRetryAt = utcNow + min(300s, 2^RetryCount * 2s + jitter)`, and when `RetryCount >= MaxRetryAttempts` (e.g., `10`), sets `Status = 2` (`DeadLettered`) and logs `Error`.
4. **Crash Recovery:** Any uncommitted SQL claim rolls back automatically on crash; `NextRetryAt` ensures failed items are retried after restart.

### D. Idempotency & Ordering
* **Latest-State Fetch:** Instead of indexing stale JSON from the outbox payload, the worker uses `AggregateId` to read the **current** state from `IProductSearchSource.GetActiveByIdAsync` (for upserts) or confirms deletion.
* **External Versioning:** Convert SQL Server's 8-byte `RowVersion` (`BIGINT` monotonic counter per DB) to `long` (`BinaryPrimitives.ReadInt64BigEndian(rowVersion)`—note SQL `rowversion` is big-endian) and pass `VersionType.External` + `Version(versionLong)` to Elasticsearch `IndexAsync` / `BulkAsync`. Elasticsearch will automatically reject any out-of-order older version with HTTP `409 Conflict` (which the worker treats as a benign no-op because a newer version is already indexed!).

---

## 9. Recommended Target Architecture & Comparison

| Approach | Data Consistency | Reliability | Recovery | Complexity | Performance | Operational Cost | Scalability | Suitability for NorthStarRebuilt |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| 1. Direct Sync (pre-commit) | High (when up) | Low (blocks SQL on ES) | Poor | Low | Poor (ES latency in SQL tx) | Low | Poor | **Not suitable** |
| 2. Best-Effort Post-Commit *(Current)* | Low (silent loss) | Medium (SQL safe) | Manual | Low | Good | Low | Medium | **Current state (insufficient)** |
| 3. **Transactional Outbox** | High (At-least-once) | High | Automatic | Medium | High (batched) | Low | High | **Ideal** (matches Inventory/Orders/Payments) |
| 4. CDC (Debezium + Kafka) | Very High | Very High | Automatic | Very High | Very High | High (Kafka/Connect) | Very High | Overkill for current stack |
| 5. SQL Server Change Tracking | High | High | Automatic | Medium | High | Low | High | Viable alternative, but requires DB-level CT |
| 6. Message Broker (RabbitMQ/Kafka) | High (with Outbox) | High | Automatic | High | Very High | Medium-High | Very High | Premature without existing broker |
| 7. Periodic Full Reindex Only | Low (high lag) | Medium | Automatic (slow) | Low | Poor at scale | Low | Poor | Only for small catalogs / backup |
| **8. Hybrid Outbox + Reconciliation** | **Guaranteed Eventual** | **Very High** | **Self-Healing** | **Medium** | **High** | **Low** | **Very High** | **Recommended Target** |

**Recommendation:** **Hybrid Transactional Outbox + Periodic Incremental Reconciliation**, reusing NorthStarRebuilt's existing SQL Server `UPDLOCK, READPAST, ROWLOCK` worker pattern.

---

## 10. Full Reindex Consistency Strategy

### Critique of Current `ReindexAllAsync`
1. **No Consistent Snapshot:** `GetAllActiveAsync` runs two separate queries (`QueryActiveProducts` and `VariantRows`) outside a `SNAPSHOT` / `REPEATABLE READ` transaction.
2. **Lost Updates & Resurrected Deletes:** Any product created, updated, or soft-deleted between `GetAllActiveAsync` and `POST /_aliases` is applied to the *old* index and lost when the alias swaps to the *new* index.
3. **Unbounded Memory:** Loads the entire catalog into `List<BaseProductProjection>` and `ProductSearchDocument[]` at once.

### Production-Grade Reindex Strategy
1. **Record Watermark:** Capture `reindexStartUtc = SYSUTCDATETIME()` before reading SQL.
2. **Keyset-Paginated Read:** Stream active products in batches of `500` ordered by `Id` (`WHERE Id > @lastId ORDER BY Id`) to bound memory.
3. **Bulk Index:** Index into `northstar-products-v{timestamp}` with `Refresh.False` and `number_of_replicas: 0` (if multi-node, restore replicas after bulk).
4. **Dual-Write / Outbox Catch-Up:** Before swapping the alias (or immediately after), replay all `SearchOutboxMessages` (or `Products WHERE UpdatedAt >= @reindexStartUtc`) into the *new* index so concurrent creates, updates, and deletes are never lost or resurrected.
5. **Refresh & Atomic Alias Swap:** `RefreshAsync` -> `POST /_aliases` -> delete old index.

---

## 11. Reconciliation Strategy

Even with an Outbox, edge cases (manual DB fixes, cross-module stock changes, expired dead-letters) can cause drift. A lightweight **Catalog Search Reconciliation Worker** should run periodically:

* **Frequency:** Incremental check every **15–30 minutes** (products modified in last window); full lightweight ID+Version sweep **nightly** (off-peak).
* **Comparison Strategy:**
  1. **SQL -> ES:** Stream `(Id, RowVersion, IsActive, IsDeleted, EffectivePrice, BrandId, CategoryId, IsInStock)` from SQL in keyset batches of `1,000`. Fetch matching `_id`s from ES via `_mget` (with `_source: ["version", "isActive", "effectivePrice", "brandId", "categoryId", "isInStock"]`).
  2. **Detect & Repair:** Any active SQL product missing in ES, or with mismatched `version` / `isInStock` / `effectivePrice` / `categoryId`, is enqueued into `SearchOutboxMessages` (never repaired inline in bulk to avoid spikes).
  3. **ES -> SQL (Orphan Check):** Scroll/PIT `_id`s in ES and verify existence/active status in SQL; any deleted/inactive product still in ES is enqueued as `ProductDeleted`.
* **Alerting & Audit:** Emit `reconciliation.mismatch_count` metric and write an `AuditEntry` (`catalog.search_reconciled`) when repairs > 0.

---

## 12. Automated Testing Strategy

Currently, all test factories (`CatalogApiFactory`, etc.) set `Elasticsearch:Enabled = false`. Add the following test suites:

1. **Unit Tests (`NorthStar.Infrastructure.Catalog.Tests`):**
   * `ElasticsearchProductSearchService`: Verify Query DSL construction for SKU exact match, `multi_match`, filters, and `BuildSort` branches.
   * `ElasticsearchProductSynchronizer`: Verify `null` from `GetActiveByIdAsync` triggers `DeleteProductAsync`, and HTTP `404` on delete is treated as success.
   * `SearchOutboxMessage`: Verify exponential backoff calculation and dead-letter transition at `MaxRetryAttempts`.
2. **Failure Injection Tests (HTTP Mock / DelegatingHandler on `ElasticsearchClient`):**
   * **SQL succeeds, ES returns HTTP 500 / 429 / Timeout:** Verify Outbox row remains `Pending` with incremented `RetryCount` and `NextRetryAt`, and succeeds on subsequent worker run.
   * **Duplicate & Out-of-Order Events:** Send `Version = 10` then `Version = 8` -> verify ES `409 Conflict` is handled cleanly and `Version = 10` remains.
3. **Integration Tests (Testcontainers `elasticsearch:8.17.4` + SQL Server):**
   * End-to-end: `CreateProduct` -> Outbox Worker -> `BrowseProducts` returns product; `SoftDeleteProduct` -> Outbox Worker -> `BrowseProducts` excludes product; `CategoryAdminService.UpdateAsync` -> Outbox Worker -> `BrowseProducts` matches new category name.
   * **Concurrency & Reindex Test:** Mutate and soft-delete products while `ReindexAllAsync` is running -> verify final alias index reflects all concurrent mutations and zero deleted products reappear.
   * **Reconciliation Test:** Manually delete a doc from ES and insert a stale doc -> run Reconciliation -> verify both are repaired.

---

## 13. Monitoring and Observability

Expose via `System.Diagnostics.Metrics.Meter` (`NorthStar.Catalog.Search`), structured Serilog logs, and `ElasticsearchHealthCheck` (`/api/health` data dictionary):

| Metric Name | Type | Description | Alert Threshold |
| :--- | :--- | :--- | :--- |
| `catalog.search.outbox.pending` | ObservableGauge | Count of `Status = 0` rows | `> 500` for 5m (Warning), `> 5000` (Critical) |
| `catalog.search.outbox.oldest_age_seconds` | ObservableGauge | Age of oldest pending outbox row | `> 60s` (Warning), `> 300s` (Critical) |
| `catalog.search.outbox.dead_letter` | ObservableGauge | Count of `Status = 2` rows | `> 0` (Page / Alert immediately) |
| `catalog.search.sync.success` / `.failure` | Counter | Sync operations succeeded vs. failed | Failure rate `> 5%` over 5m |
| `catalog.search.sync.retry` | Counter | Total retry attempts | Sustained spike |
| `catalog.search.sync.duration_ms` | Histogram | ES indexing latency | `p95 > 1000ms` |
| `catalog.search.reconcile.mismatches` | Counter | Drift items detected by reconciliation | `> 0` on consecutive runs |
| `catalog.search.reindex.duration_ms` | Histogram | Full reindex duration | `> 2x` baseline |

---

## 14. Prioritized Implementation Roadmap (P0–P3)

### P0 — Critical Consistency & Data-Loss Risks
1. **Implement Catalog Search Transactional Outbox:**
   * *Change:* Add `SearchOutboxMessage` entity + EF migration `[catalog].[SearchOutboxMessages]`; write outbox rows inside `CatalogUnitOfWork` in `ProductCommandExecutor`; add `CatalogSearchOutboxWorker` (`UPDLOCK, READPAST, ROWLOCK`).
   * *Files:* `NorthStar.Persistence.Catalog/CatalogDbContext.cs`, `ProductCommandExecutor.cs`, new `SearchOutboxMessage.cs`, `CatalogSearchOutboxProcessor.cs`, `CatalogSearchOutboxWorker.cs`.
   * *Complexity:* Medium. *Risk:* Low (isolated to Catalog; pattern proven in Orders/Inventory/Payments).
   * *Acceptance Criteria:* Killing ES during product create/update/delete, then restarting ES, automatically syncs 100% of missed changes without manual reindex.
2. **Throw on Non-2xx ES Responses in Synchronizer:**
   * *Change:* In `ElasticsearchProductSynchronizer`, throw on `!response.IsValidResponse` (except `404` on delete and `409` on external version conflict) so the Outbox worker retries.
   * *Acceptance Criteria:* HTTP `429`/`500` increments `RetryCount` instead of silently dropping the update.

### P1 — Reliability & Automatic Recovery
3. **Category & Brand Rename Propagation:**
   * *Change:* In `CategoryAdminService.UpdateAsync` (and future Brand update), enqueue a `CategoryUpdated` outbox event inside the transaction; worker fans out to all active `ProductId`s in that category.
   * *Acceptance Criteria:* Renaming a category updates `categoryName` for all its products in ES within the outbox poll interval.
4. **External Versioning (`RowVersion` -> ES `version_type=external`):**
   * *Change:* Include numeric `RowVersion` on `ProductSearchDocument` and pass `VersionType.External` on index/bulk.
   * *Acceptance Criteria:* Out-of-order syncs cannot overwrite newer documents.
5. **Reindex Catch-Up & Fix `_indexEnsured`:**
   * *Change:* Replay outbox/updated products from `reindexStartUtc` before alias swap; remove static `_indexEnsured` cache or reset on `404`.
   * *Acceptance Criteria:* Products created/updated/deleted during `ReindexAllAsync` are accurately reflected after alias swap.

### P2 — Scalability & Performance
6. **Keyset-Paginated `ProductSearchSource.GetAllActiveAsync`:**
   * *Change:* Stream in batches of `500` instead of loading all products + variants into memory at once.
7. **Periodic Reconciliation Worker & Cross-Module Stock Sync:**
   * *Change:* Add nightly + 30-min incremental reconciliation job; optionally publish `Inventory` stock-availability changes to Catalog's outbox.

### P3 — Advanced Optimization
8. **Automated Testcontainers ES Integration Suite & OpenTelemetry Metrics:**
   * *Change:* Add `Testcontainers.Elasticsearch` tests for failure injection, concurrency, and reindex; wire `Meter` metrics to Prometheus/OTel dashboards.

---

## 15. Final Architectural Recommendations

1. **Adopt the Transactional Outbox in Catalog immediately (P0)** — reuse the exact `UPDLOCK, READPAST, ROWLOCK` pattern already battle-tested in `OrdersOutboxProcessor.cs`.
2. **Never swallow Elasticsearch write errors silently** — surface transient errors to the Outbox retry loop with exponential backoff and dead-letter alerting.
3. **Use SQL `RowVersion` with Elasticsearch `version_type=external`** to make out-of-order and duplicate deliveries strictly idempotent.
4. **Protect Full Reindexes with a Watermark + Outbox Catch-Up** so zero-downtime alias swaps also guarantee zero-loss data consistency.
5. **Add Periodic Reconciliation** as the final safety net so any unexpected drift is automatically detected, audited, and repaired.

---

## 16. Technical Glossary

* **Transactional Outbox:** Pattern where business state and an integration/sync event are committed in the same ACID SQL transaction, then relayed asynchronously by a worker.
* **`UPDLOCK, READPAST, ROWLOCK`:** SQL Server table hints allowing multiple worker instances to claim distinct pending outbox rows concurrently without blocking each other.
* **External Versioning (`version_type=external`):** Elasticsearch concurrency control where the caller supplies a monotonic version number; ES rejects writes with a version `<=` the stored version (`409 Conflict`).
* **Dead-Letter Queue (DLQ):** Terminal state (`Status = 2`) for outbox events that exceed `MaxRetryAttempts`, preserving them for inspection and manual replay.
* **Watermark:** A timestamp or sequence ID recorded before a bulk snapshot begins, used to replay subsequent changes after the snapshot completes.

---

## 17. Complete Source Code Reference

* [ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs) — SQL commit, `SyncSearchSafelyAsync`, cache invalidation.
* [CatalogUnitOfWork.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/Application/CatalogUnitOfWork.cs) — EF Core `BeginTransactionAsync`, `SaveChangesAsync`, `CommitAsync`, `RollbackAsync`.
* [ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs) — `SyncProductAsync`, `DeleteProductAsync`, `_indexEnsured`.
* [ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs) — `EnsureIndexAsync`, `ReindexAllAsync`, `CreateConfiguredIndexAsync`.
* [ElasticsearchProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs) — `SearchAsync`, `AutocompleteAsync`.
* [ElasticsearchHealthCheck.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs) — `ElasticsearchHealthCheck`, `ElasticsearchStartupHostedService`.
* [ProductSearchSource.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs) — `GetAllActiveAsync`, `GetActiveByIdAsync`.
* [CategoryAdminService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/Categories/CategoryAdminService.cs) — `UpdateAsync` (no ES sync).
* [CreateCatalogLookup.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/CreateCatalogLookup.cs) — `CreateBrandHandler`, `CreateCategoryHandler`.
* [BrowseProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs) & [AutocompleteProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/AutocompleteProducts.cs) — ES primary + SQL fallback.
* [ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs) & [AdminProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/AdminProductsController.cs) — HTTP endpoints & authoritative stock overlay.
* [CatalogCacheInvalidator.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Caching/CatalogCacheInvalidator.cs) — Redis/HybridCache invalidation.
* [OrdersOutboxProcessor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Orders/Background/OrdersOutboxProcessor.cs) & [OrderOutboxMessage.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Orders/Outbox/OrderOutboxMessage.cs) — Existing repo Outbox reference pattern.
