# Elasticsearch Deep Dive — NorthStarRebuilt

> **Document Scope & Grounding**
> This document explains how Elasticsearch works in general and how it is implemented, configured, synchronized, queried, and operated inside **NorthStarRebuilt**. Every class name, file path, line number, configuration key, and behavior described as "Implemented" is directly verified against the repository source code. Where a concept describes Elasticsearch's internal engine, a recommended improvement, or a feature not currently implemented in this codebase, it is explicitly labeled as such.

---

## Table of Contents

1. [Executive Overview](#1-executive-overview)
2. [Elasticsearch Fundamentals](#2-elasticsearch-fundamentals)
3. [Project Integration Architecture](#3-project-integration-architecture)
4. [Configuration and Initialization](#4-configuration-and-initialization)
5. [Indexes, Mappings, and Settings](#5-indexes-mappings-and-settings)
6. [Data Indexing Lifecycle](#6-data-indexing-lifecycle)
7. [Data Synchronization](#7-data-synchronization)
8. [Analyzers and Text Processing](#8-analyzers-and-text-processing)
9. [Search Implementation](#9-search-implementation)
10. [Query DSL Walkthrough](#10-query-dsl-walkthrough)
11. [Practical Code Walkthrough](#11-practical-code-walkthrough)
12. [Architecture Diagrams](#12-architecture-diagrams)
13. [Performance Analysis](#13-performance-analysis)
14. [Troubleshooting Guide](#14-troubleshooting-guide)
15. [Maintenance Guide](#15-maintenance-guide)
16. [Learning Roadmap](#16-learning-roadmap)
17. [Glossary of Elasticsearch Terminology](#17-glossary-of-elasticsearch-terminology)
18. [Complete Project File Reference](#18-complete-project-file-reference)

---

## 1. Executive Overview

### What Elasticsearch Does in NorthStarRebuilt

**Actual Project Implementation:**
NorthStarRebuilt is a modular ASP.NET Core (.NET 10) e-commerce backend with SQL Server as its system of record and Redis/HybridCache for read caching. Elasticsearch (`8.17.4`, accessed via the official `Elastic.Clients.Elasticsearch` `8.17.4` .NET client) is integrated **exclusively into the Catalog module** to power two public storefront read paths:

1. **Product Browse & Full-Text Search** (`GET /api/catalog/products`) — handled by `BrowseProductsHandler` ([BrowseProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs)) delegating to `ElasticsearchProductSearchService.SearchAsync`.
2. **Product Autocomplete** (`GET /api/catalog/products/autocomplete`) — handled by `AutocompleteProductsHandler` ([AutocompleteProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/AutocompleteProducts.cs)) delegating to `ElasticsearchProductSearchService.AutocompleteAsync`.

All other Catalog queries—including single-product details (`GET /api/catalog/products/{productId}`), product reviews, category/brand lookups, and all **Admin** product listings (`GET /api/catalog/admin/products`)—query SQL Server directly and do not use Elasticsearch.

### Architectural Design Principles in This Codebase

* **SQL Server as Source of Truth:** Product writes always commit to SQL Server first (`CatalogDbContext`), and Elasticsearch is updated afterward as a read-optimized search projection.
* **Graceful Degradation (SQL Fallback):** If Elasticsearch is disabled (`Elasticsearch:Enabled = false`), unreachable, or returns an invalid HTTP response, `BrowseProductsHandler` and `AutocompleteProductsHandler` catch non-cancellation exceptions, log a warning, and transparently fall back to `IProductReadRepository.ListAsync` on SQL Server.
* **Zero-Downtime Alias-Based Reindexing:** Writes and searches target an index alias (`northstar-products` by default) rather than a physical index name. Full reindexes build a new timestamped index (`northstar-products-v{yyyyMMddHHmmss}`), bulk-load active products, atomically swap the alias, and delete the superseded index.
* **Strict Mapping & Custom Analysis:** The index is created with `dynamic: "strict"` and custom analyzers (`product_text_analyzer`, `autocomplete_index_analyzer`, `autocomplete_search_analyzer`) plus a `lowercase_normalizer`.

### Summary of Implemented vs. Not-Implemented Capabilities

| Capability | Status in NorthStarRebuilt | Notes |
| :--- | :--- | :--- |
| Full-text search (`multi_match`, `match`, `match_phrase`) | **Implemented** | Used in `SearchAsync` and `AutocompleteAsync` |
| Exact & prefix/edge-ngram matching | **Implemented** | `term` on `sku`, `match_phrase_prefix`, `edge_ngram` subfields |
| Fuzzy typo tolerance | **Implemented** | `Fuzziness("AUTO")` with `PrefixLength = 1` |
| Filtering (`isActive`, `brandId`, `categoryId`, `isFeatured`) | **Implemented** | `bool.filter` clauses in `SearchAsync` |
| Sorting & offset pagination (`from`/`size`) | **Implemented** | `_score`, `isFeatured`, `name.keyword`, `sku`, `basePrice`, `averageRating`, `createdAt`, `id` |
| Zero-downtime alias swap reindexing | **Implemented** | `ElasticsearchProductIndexer.ReindexAllAsync` |
| Synchronous post-commit single-product sync | **Implemented** | `ProductCommandExecutor` -> `ElasticsearchProductSynchronizer` |
| Health check integration | **Implemented** | `ElasticsearchHealthCheck` (`Degraded` on failure, `ready` & `search` tags) |
| Range queries (e.g., price min/max, rating min) | **Not Implemented** | `basePrice`, `effectivePrice`, `averageRating` are mapped as `double` but not queried by range |
| Aggregations / facets (brand counts, price buckets) | **Not Implemented** | No `.Aggregations(...)` calls exist |
| Search result highlighting | **Not Implemented** | No `.Highlight(...)` configuration |
| Outbox / async retry queue for failed ES syncs | **Not Implemented** | Sync failures are logged as warnings and dropped until manual reindex |
| Automated unit/integration tests for ES classes | **Not Implemented** | All test factories explicitly set `Elasticsearch:Enabled = false` |

---

## 2. Elasticsearch Fundamentals

This chapter explains core Elasticsearch concepts (Elasticsearch internal behavior) and connects each concept directly to how NorthStarRebuilt configures and uses it.

### A. Elasticsearch Architecture

#### What Elasticsearch Is and Why NorthStarRebuilt Uses It
*Elasticsearch Internal Behavior:* Elasticsearch is a distributed, RESTful search and analytics engine built on top of **Apache Lucene**. Unlike relational databases (like SQL Server) that store rows in B-tree tables and rely on `LIKE '%term%'` scans for arbitrary substring matching, Elasticsearch tokenizes text into inverted indexes, enabling millisecond full-text relevance scoring, typo tolerance (fuzzy matching), and prefix/edge-ngram autocomplete.

*Actual Project Implementation:* In NorthStarRebuilt, SQL Server's fallback search ([ProductReadRepository.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductReadRepository.cs#L22-L24)) uses `.Contains(...)` (`LIKE '%...%'`) and `CASE`-based scoring in [ProductSearchRanking.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/Search/ProductSearchRanking.cs#L14-L20). Elasticsearch replaces that for public storefront browsing and autocomplete with tokenized, weighted, typo-tolerant relevance ranking.

#### Nodes and Clusters
*Elasticsearch Internal Behavior:* A **node** is a single running Elasticsearch JVM process. A **cluster** is a collection of one or more nodes sharing a `cluster.name` that coordinate data storage and query execution.

*Actual Project Implementation:* In [docker-compose.yml](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/docker-compose.yml#L98-L135), NorthStarRebuilt runs a **single-node cluster**:
* `cluster.name: northstar-local-cluster`
* `node.name: northstar-es-01`
* `discovery.type: single-node`

#### Indices, Documents, and Shards (Primary & Replica)
*Elasticsearch Internal Behavior:*
* An **index** is a logical namespace for documents sharing a mapping and settings (analogous to a SQL table, though backed by Lucene shards).
* A **document** is a JSON object stored in an index with a unique `_id`.
* Every index is split into one or more **primary shards** (each primary shard is a complete Apache Lucene index). **Replica shards** are copies of primary shards used for failover and read scaling.

*Actual Project Implementation:*
* [ElasticsearchOptions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs#L16-L17) defaults to `NumberOfShards = 1` and `NumberOfReplicas = 0`.
* Each document corresponds to one active product (`ProductSearchDocument`), keyed by `product.Id.ToString("D")` (GUID in hyphenated `D` format).
* Because `NumberOfReplicas = 0`, a single-node local cluster remains `green` instead of `yellow` (a single node cannot allocate replica shards onto itself).

#### Segments, Lucene, and Inverted Indexes
*Elasticsearch Internal Behavior:* Inside each shard, Apache Lucene writes immutable **segments** to disk. Each segment contains an **inverted index**: a sorted dictionary mapping every analyzed **term** (e.g., `"jacket"`) to a **postings list** of document IDs (and term frequencies/positions) containing that term. Because segments are immutable, updates mark the old document as deleted in a `.del` bitmap and index a new version of the document.

#### Near Real-Time (NRT) Search: Refresh, Flush, and Merge
*Elasticsearch Internal Behavior:*
1. **Index / In-Memory Buffer & Translog:** When a document arrives, it is written to an in-memory indexing buffer and appended to an on-disk **translog** (transaction log) for durability. At this moment, the document is **not yet searchable**.
2. **Refresh:** Periodically (controlled by `refresh_interval`, default `1s`), Lucene writes the in-memory buffer to a new immutable segment in the OS filesystem cache and opens a new `IndexReader`. Once refreshed, the document is **searchable** (hence *Near Real-Time*).
3. **Flush:** Periodically, Lucene fsyncs segments to disk and truncates the translog.
4. **Merge:** Background threads merge small segments into larger ones and physically expunge documents marked as deleted.

*Actual Project Implementation:*
* Index creation explicitly sets `refresh_interval = "1s"` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L204)).
* **Bulk reindexing** passes `Refresh.False` per batch of 200 documents and calls `client.Indices.RefreshAsync(nextIndexName)` once at the end ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L91-L124)), maximizing bulk throughput.
* **Single-product sync/delete** passes `Refresh.WaitFor` ([ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs#L40-L64)), blocking the HTTP request until the next refresh makes the change visible to subsequent searches.

#### Cluster Health
*Elasticsearch Internal Behavior:*
* **Green:** All primary and replica shards are allocated.
* **Yellow:** All primary shards are allocated, but one or more replica shards are unallocated.
* **Red:** At least one primary shard is unallocated (data is unavailable).

*Actual Project Implementation:* `ElasticsearchHealthCheck` ([ElasticsearchHealthCheck.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs#L41-L43)) maps `Red` to `HealthStatus.Degraded` (not `Unhealthy`, so `/health/ready` stays `200 OK` because SQL fallback is available) and `Green`/`Yellow` to `HealthStatus.Healthy`.

---

### B. Data Storage and Indexing Concepts

#### Core Distinctions

| Concept Pair | Explanation | How It Applies in NorthStarRebuilt |
| :--- | :--- | :--- |
| **Index vs. Document** | An **index** is the container/schema; a **document** is a single JSON record inside it. | Index: `northstar-products-v1` (via alias `northstar-products`). Document: `ProductSearchDocument` serialized as JSON with `_id = Id.ToString("D")`. |
| **Mapping vs. Settings** | **Settings** configure shard count, replicas, refresh interval, and custom analyzers/normalizers. **Mappings** define field names, data types, and how each field is analyzed. | Both are defined together in `CreateConfiguredIndexAsync` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L198-L331)). |
| **Text vs. Keyword** | `text` is analyzed (split into tokens, lowercased, etc.) for full-text search. `keyword` is stored as a single exact value (optionally normalized) for exact filtering, sorting, and aggregations. | `name` is `text` with a `name.keyword` subfield for exact sorting; `brandId` and `categoryId` are `keyword`; `sku` is `keyword` (with `sku.text` and `sku.autocomplete` subfields). |
| **Dynamic vs. Explicit Mapping** | Dynamic mapping infers field types automatically on first write. Explicit mapping defines every field upfront; `dynamic: "strict"` rejects unknown fields. | NorthStarRebuilt uses **explicit mapping with `dynamic = "strict"`** ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L249)). |
| **Indexing vs. Updating** | Full indexing (`IndexAsync`) replaces the entire document at `_id`. Partial update (`UpdateAsync`) modifies only specified fields or runs a script. | NorthStarRebuilt **always** performs full document replacement via `client.IndexAsync(doc, ...)` in `ElasticsearchProductSynchronizer.SyncProductAsync`. Partial updates are not used. |
| **Bulk API vs. Individual Indexing** | Individual indexing sends one HTTP request per document. The `_bulk` API batches many index/delete operations into a single NDJSON HTTP request. | `ElasticsearchProductIndexer.ReindexAllAsync` uses `client.BulkAsync` in batches of `200`; `ElasticsearchProductSynchronizer` uses individual `IndexAsync` / `DeleteAsync`. |

---

### C. Key Takeaways & Check Your Understanding (Level 1)

* **Key Takeaways:**
  * NorthStarRebuilt uses Elasticsearch as a **read-only search projection** of active SQL Server products, never as the primary database.
  * Because `ElasticsearchHealthCheck` reports `Degraded` (not `Unhealthy`) and query handlers fall back to SQL Server, the API remains operational even if Elasticsearch is down.
  * `NumberOfShards = 1` and `NumberOfReplicas = 0` are tuned for local single-node development.
* **Questions to Test Understanding:**
  1. Why does `ElasticsearchProductSynchronizer` use `Refresh.WaitFor` while `ElasticsearchProductIndexer` uses `Refresh.False`?
  2. What happens to `GET /health/ready` if the Elasticsearch container is stopped?
  3. Why does `CreateConfiguredIndexAsync` set `dynamic = "strict"`?

---

## 3. Project Integration Architecture

NorthStarRebuilt follows a clean/modular architecture per domain (`Api` -> `Application` -> `Domain` / `Persistence` / `Infrastructure`).

### Layer Responsibilities

1. **Host Composition (`NorthStarRebuilt`)**
   * [ModuleRegistrationExtensions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/Startup/ModuleRegistrationExtensions.cs#L72-L89) calls `services.AddCatalogApplication()` and `services.AddCatalogInfrastructure(configuration)`.
   * [HostCommand.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/Startup/HostCommand.cs#L98-L121) exposes a CLI command `--reindex-products` that runs `IProductSearchIndexer.ReindexAllAsync` and exits before starting Kestrel.
2. **API Layer (`NorthStar.Api.Catalog`)**
   * [ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs) dispatches `BrowseProducts` and `AutocompleteProducts` via MediatR `ISender`. It applies `[EnableRateLimiting(AuthPolicies.CatalogSearchRateLimit)]` and `[ResponseCache(...)]`.
   * [AdminProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/AdminProductsController.cs#L44-L68) exposes `POST /api/catalog/admin/products/reindex` (protected by `AuthPolicies.CatalogManage`), dispatches `ReindexProductSearch`, and writes an audit log entry (`catalog.search_reindexed`).
3. **Application Layer (`NorthStar.Application.Catalog`)**
   * [IProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Abstractions/IProductSearchService.cs) defines the four ports:
     * `IProductSearchService` (querying)
     * `IProductSearchSynchronizer` (single-product sync/delete; defaults to `NullProductSearchSynchronizer.Instance` in `AddCatalogApplication`)
     * `IProductSearchIndexer` (index creation & full reindex)
     * `IProductSearchSource` (reading active products from SQL Server for indexing)
   * [BrowseProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs) implements `ICacheableQuery` (so Redis/HybridCache wraps the handler!) and falls back to `IProductReadRepository`.
   * [AutocompleteProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/AutocompleteProducts.cs) does **not** implement `ICacheableQuery` (relies only on HTTP `[ResponseCache(Duration = 30)]`) and falls back to `IProductReadRepository`.
   * [ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs) wraps all product mutations (`CreateAsync`, `ApplyAsync`), commits SQL, calls `_searchSynchronizer.SyncProductAsync`, and invalidates cache.
4. **Persistence Layer (`NorthStar.Persistence.Catalog`)**
   * [ProductSearchSource.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs) implements `IProductSearchSource` using `CatalogDbContext` (`AsNoTracking()`), joining `BrandRows`, `CategoryRows`, `ImageRows`, and `VariantRows` into `ProductIndexDocument` records.
5. **Infrastructure Layer (`NorthStar.Infrastructure.Catalog`)**
   * [DependencyInjection.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/DependencyInjection.cs#L34-L70) conditionally registers `ElasticsearchClient`, `ElasticsearchProductSearchService`, `ElasticsearchProductIndexer`, replaces `IProductSearchSynchronizer` with `ElasticsearchProductSynchronizer`, registers `ElasticsearchStartupHostedService`, and always registers `ElasticsearchHealthCheck`.

---

## 4. Configuration and Initialization

### NuGet Dependencies

In [NorthStar.Infrastructure.Catalog.csproj](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/NorthStar.Infrastructure.Catalog.csproj#L9):
```xml
<PackageReference Include="Elastic.Clients.Elasticsearch" Version="8.17.4" />
```
No other projects reference Elasticsearch packages directly.

### Configuration Options (`ElasticsearchOptions`)

Defined in [ElasticsearchOptions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs#L5-L19) under section `"Elasticsearch"`:

| Property | Default in Code | `appsettings.json` | `appsettings.Development.json` | `docker-compose.yml` (`api` env) |
| :--- | :--- | :--- | :--- | :--- |
| `Enabled` | `false` | `false` | `true` | `"true"` |
| `Url` | `"http://127.0.0.1:9200"` | `"http://127.0.0.1:9200"` | `"http://127.0.0.1:9200"` | `"http://elasticsearch:9200"` |
| `Username` | `"elastic"` | `"elastic"` | `"elastic"` | `"elastic"` |
| `Password` | `null` | *(not set)* | *(not set; user secrets/env)* | `${ELASTIC_PASSWORD:-}` |
| `IndexAlias` | `"northstar-products"` | `"northstar-products"` | `"northstar-products"` | *(inherits default)* |
| `IndexPrefix` | `"northstar-products-v"` | `"northstar-products-v"` | `"northstar-products-v"` | *(inherits default)* |
| `RequestTimeoutSeconds` | `10` | `10` | `3` | *(inherits default)* |
| `NumberOfShards` | `1` | `1` | `1` | *(inherits default)* |
| `NumberOfReplicas` | `0` | `0` | `0` | *(inherits default)* |
| `AutoIndexOnStartup` | `true` | `true` | `true` | *(inherits default)* |

### Startup Validation (`ElasticsearchOptionsValidator`)

`AddElasticsearchCatalogSearch` binds `ElasticsearchOptions` with `.ValidateOnStart()` using `ElasticsearchOptionsValidator` ([ElasticsearchOptions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs#L21-L53)):
* If `Enabled == false`, validation succeeds immediately.
* If `Enabled == true`:
  * `Url` must be a valid absolute `http` or `https` URI.
  * `IndexAlias` and `IndexPrefix` must be non-empty.
  * `RequestTimeoutSeconds` must be between `1` and `120` *(Note: `DependencyInjection.cs` line 49 additionally clamps this to `Math.Clamp(cfg.RequestTimeoutSeconds, 2, 60)` when constructing `ElasticsearchClientSettings`.)*
  * `NumberOfShards` must be between `1` and `10`.
  * `NumberOfReplicas` must be between `0` and `5`.

### Client Initialization & DI Registration

In [DependencyInjection.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/DependencyInjection.cs#L41-L69):
1. `AddElasticsearchCatalogSearch` reads `Elasticsearch` synchronously during service registration (`bound = configuration.GetSection("Elasticsearch").Get<ElasticsearchOptions>() ?? new ElasticsearchOptions()`).
2. **Only when `bound.Enabled` is `true`:**
   * Registers `ElasticsearchClient` as a **Singleton** with `DefaultIndex(cfg.IndexAlias)`, clamped `RequestTimeout`, and optional `BasicAuthentication(cfg.Username, cfg.Password)` (applied only if both `Username` and `Password` are non-whitespace).
   * Registers `IProductSearchService` -> `ElasticsearchProductSearchService` (**Singleton**).
   * Registers `IProductSearchIndexer` -> `ElasticsearchProductIndexer` (**Scoped**).
   * Replaces `IProductSearchSynchronizer` (`NullProductSearchSynchronizer`) with `ElasticsearchProductSynchronizer` (**Scoped**).
   * Registers `ElasticsearchStartupHostedService` (`IHostedService`).
3. **Always** (even if `Enabled == false`):
   * Registers `ElasticsearchHealthCheck` under name `"elasticsearch"`, `failureStatus: HealthStatus.Degraded`, tags `["ready", "search"]`, timeout `5s`.

### Startup Hosted Service (`ElasticsearchStartupHostedService`)

On application startup ([ElasticsearchHealthCheck.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs#L52-L101)):
1. Checks `cfg.Enabled && cfg.AutoIndexOnStartup`; returns immediately if either is `false`.
2. Creates an async DI scope and checks `client.Indices.ExistsAliasAsync(cfg.IndexAlias)`.
3. If the alias does **not** exist -> logs info and calls `indexer.ReindexAllAsync(cancellationToken)`.
4. If the alias exists -> calls `client.CountAsync<ProductSearchDocument>(c => c.Indices(cfg.IndexAlias))`. If `Count == 0`, calls `indexer.ReindexAllAsync(cancellationToken)`. Otherwise logs `"Elasticsearch alias {Alias} ready with {DocumentCount} indexed products."`.
5. Catches any non-cancellation exception, logs a warning, and allows the host to finish starting with SQL fallback active.

### Docker Compose Infrastructure

In [docker-compose.yml](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/docker-compose.yml#L98-L197):
* **`elasticsearch` service:** `docker.elastic.co/elasticsearch/elasticsearch:8.17.4`, loopback-bound `127.0.0.1:9200:9200`, `ES_JAVA_OPTS: "-Xms512m -Xmx512m"`, `mem_limit: 1200m`, `ulimits.memlock: -1`, `xpack.security.enabled: "true"`, HTTP & transport SSL disabled (`"false"`), ML & monitoring collection disabled, persistent volume `northstar-es-data`.
* **`elasticsearch-init` service:** One-shot container that waits for `elasticsearch` healthcheck and sets the `kibana_system` user password via `POST /_security/user/kibana_system/_password`.
* **`kibana` service:** `docker.elastic.co/kibana/kibana:8.17.4` on `127.0.0.1:5601:5601`, `NODE_OPTIONS: "--max-old-space-size=512"`, `mem_limit: 900m`.
* Environment variables are documented in [.env.example](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/.env.example#L5-L12).

---

## 5. Indexes, Mappings, and Settings

### Naming & Alias Strategy

* **Alias Name (`IndexAlias`):** `northstar-products`
* **Initial Index Name:** `{IndexPrefix}1` -> `northstar-products-v1` (used when `EnsureIndexAsync` runs or when `ReindexAllAsync` finds zero existing indices for the alias).
* **Subsequent Reindex Names:** `{IndexPrefix}{yyyyMMddHHmmss}` (UTC timestamp, e.g., `northstar-products-v20261218133000`), resolved by `ResolveTargetIndexName` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L186-L194)).

### Index Settings

Defined in `ElasticsearchProductIndexer.CreateConfiguredIndexAsync` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L200-L245)):
* `number_of_shards`: `_options.NumberOfShards` (default `1`)
* `number_of_replicas`: `_options.NumberOfReplicas` (default `0`)
* `refresh_interval`: `"1s"`
* `analysis`: 1 custom normalizer, 1 custom token filter, and 3 custom analyzers (detailed in [Chapter 8](#8-analyzers-and-text-processing)).

### Complete Field Mapping Table

`mappings.dynamic` is set to `"strict"` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L249-L330)). Attempting to index an undeclared field will cause Elasticsearch to reject the document with a `strict_dynamic_mapping_exception`.

| JSON Field | `ProductSearchDocument` Property | ES Type | Analyzer / Normalizer | Subfields (`fields`) | Indexed? | Purpose in Queries |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `id` | `Id` (`Guid`) | `keyword` | — | — | Yes | Tie-breaker sort (`id asc`), `_source` |
| `name` | `Name` (`string`) | `text` | `product_text_analyzer` | `keyword` (`lowercase_normalizer`), `autocomplete` (`autocomplete_index_analyzer` / `autocomplete_search_analyzer`) | Yes | Full-text, phrase, prefix, autocomplete, sort (`name.keyword`) |
| `description` | `Description` (`string`) | `text` | `product_text_analyzer` | — | Yes | Full-text `multi_match` (`^1.5`) |
| `sku` | `SKU` (`string`) | `keyword` | `lowercase_normalizer` | `text` (`product_text_analyzer`), `autocomplete` (`autocomplete_index_analyzer` / `autocomplete_search_analyzer`) | Yes | Exact boost (`^25`), strict `sku.text`, autocomplete, sort (`sku`) |
| `basePrice` | `BasePrice` (`decimal`) | `double` | — | — | Yes | Sort (`basePrice`), `_source` |
| `discountPrice` | `DiscountPrice` (`decimal?`) | `double` | — | — | Yes | `_source` projection |
| `effectivePrice` | `EffectivePrice` (`decimal`) | `double` | — | — | Yes | Indexed (`DiscountPrice ?? BasePrice`), not currently queried/sorted |
| `isActive` | `IsActive` (`bool`) | `boolean` | — | — | Yes | Mandatory `filter` (`isActive = true`) |
| `isFeatured` | `IsFeatured` (`bool`) | `boolean` | — | — | Yes | Optional `filter`, relevance tie-breaker sort |
| `averageRating` | `AverageRating` (`decimal`) | `double` | — | — | Yes | Sort (`averageRating`), `_source` |
| `version` | `Version` (`string`) | `keyword` | — | — | **No** (`index: false`) | Optimistic concurrency token returned in `_source` |
| `brandId` | `BrandId` (`Guid?`) | `keyword` | — | — | Yes | Exact `term` filter |
| `brandName` | `BrandName` (`string?`) | `text` | `product_text_analyzer` | `keyword` (`lowercase_normalizer`), `autocomplete` (`autocomplete_index_analyzer` / `autocomplete_search_analyzer`) | Yes | Full-text `multi_match` (`^3`), autocomplete |
| `categoryId` | `CategoryId` (`Guid?`) | `keyword` | — | — | Yes | Exact `term` filter |
| `categoryName` | `CategoryName` (`string?`) | `text` | `product_text_analyzer` | `keyword` (`lowercase_normalizer`), `autocomplete` (`autocomplete_index_analyzer` / `autocomplete_search_analyzer`) | Yes | Full-text `multi_match` (`^3`), autocomplete |
| `createdAt` | `CreatedAt` (`DateTime`) | `date` | — | — | Yes | Default sort (`createdAt desc`) when no search term |
| `deletedAt` | `DeletedAt` (`DateTime?`) | `date` | — | — | Yes | `_source` projection (only active/non-deleted products are indexed) |
| `mainImageUrl` | `MainImageUrl` (`string?`) | `keyword` | — | — | **No** (`index: false`) | `_source` projection only |
| `isInStock` | `IsInStock` (`bool`) | `boolean` | — | — | Yes | `_source` projection |
| `sizes` | `Sizes` (`IReadOnlyList<string>`) | `keyword` | `lowercase_normalizer` | — | Yes | `multi_match` (`sizes^1.5`) |
| `colors` | `Colors` (`IReadOnlyList<string>`) | `keyword` | `lowercase_normalizer` | — | Yes | `multi_match` (`colors^2`) |

> **Important Note on Numeric Types:** `BasePrice`, `DiscountPrice`, `EffectivePrice`, and `AverageRating` are C# `decimal` values mapped to Elasticsearch `double` (IEEE 754 floating-point) rather than `scaled_float`. For display, exact `decimal` values are preserved in `_source` JSON; for sorting/range comparisons, `double` precision is used.

---

## 6. Data Indexing Lifecycle

### Step-by-Step: From Domain Mutation to Searchable Segment

1. **Application Data Creation / Mutation:**
   An admin calls an endpoint on `AdminProductsController` (e.g., `POST /api/catalog/admin/products` -> `CreateProduct`, or `PUT` / `DELETE` commands). All 17 product mutation handlers delegate to `ProductCommandExecutor` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs)).
2. **SQL Server Commit:**
   `ProductCommandExecutor` executes the domain change inside `ICatalogUnitOfWork`, verifies optimistic concurrency (`RowVersion`), and calls `await unitOfWork.CommitAsync(cancellationToken)`.
3. **Reaching the Elasticsearch Integration Layer:**
   Immediately after SQL commit, `ProductCommandExecutor` calls `SyncSearchSafelyAsync(productId, invalidationReason, cancellationToken)` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L109-L120)), which invokes `IProductSearchSynchronizer.SyncProductAsync(productId)`.
4. **Hydration from SQL Read Model:**
   `ElasticsearchProductSynchronizer.SyncProductAsync` ([ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs#L18-L55)) ensures the index exists (once per process via `static volatile bool _indexEnsured`), then calls `IProductSearchSource.GetActiveByIdAsync(productId)`.
   `ProductSearchSource` ([ProductSearchSource.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs#L24-L121)) queries `Products` where `IsActive == true` (and `!IsDeleted` via EF Core's global query filter `CatalogQueryFilters.SoftDeletion`), joins `Brands` and `Categories`, picks the main image, and runs a second query on `ProductVariants` (`Where(v => ids.Contains(v.ProductId) && v.IsActive)`) to compute `isInStock`, distinct sorted `Sizes`, and distinct sorted `Colors`.
5. **Transformation & Serialization:**
   `ProductSearchDocument.FromSource(activeProduct)` ([ProductSearchDocument.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ProductSearchDocument.cs#L30-L53)) maps the record, computes `EffectivePrice = source.DiscountPrice ?? source.BasePrice`, and normalizes `CreatedAt`/`DeletedAt` to `DateTimeKind.Utc`. `Elastic.Clients.Elasticsearch` serializes the object to camelCase JSON (matching the explicit mapping keys).
6. **Indexing Request & Near Real-Time Visibility:**
   `client.IndexAsync(doc, idx => idx.Index(_options.IndexAlias).Id(productId.ToString("D")).Refresh(Refresh.WaitFor))` sends `PUT /northstar-products/_doc/{guid}?refresh=wait_for`.
   Elasticsearch writes to the translog and indexing buffer, runs the configured analyzers on `name`, `description`, `sku.text`, `brandName`, `categoryName`, and the `.autocomplete` subfields, and holds the HTTP response until the next 1-second refresh opens a new searchable Lucene segment.
7. **Updates and Deletes:**
   * **Updates** (e.g., `UpdateProduct`, `AddVariant`, `RestockVariant`, `AddProductReview`): Follow the exact same `SyncProductAsync` -> `IndexAsync` path, replacing the document in full.
   * **Deactivation / Soft-Delete** (`DeactivateProduct`, `SoftDeleteProduct`): `source.GetActiveByIdAsync(productId)` returns `null` (because `IsActive == false` or `IsDeleted == true`). `ElasticsearchProductSynchronizer` detects `null` and calls `DeleteProductAsync(productId)` -> `DELETE /northstar-products/_doc/{guid}?refresh=wait_for`. HTTP `404` is treated as benign (already absent).

### Bulk Reindexing (`ReindexAllAsync`)

Triggered via `POST /api/catalog/admin/products/reindex`, CLI `--reindex-products`, or `ElasticsearchStartupHostedService`:
1. `source.GetAllActiveAsync` loads **all** active, non-deleted products and their active variants into memory.
2. `ResolveTargetIndexName` selects `northstar-products-v1` (if no alias indices exist) or `northstar-products-v{yyyyMMddHHmmss}`.
3. Creates the new index with `CreateConfiguredIndexAsync`.
4. Chunks documents into batches of `200` and calls `client.BulkAsync` with `Refresh.False`.
5. Calls `client.Indices.RefreshAsync(nextIndexName)` once.
6. Sends a single atomic `POST /_aliases` request removing the alias from all old indices and adding it (`is_write_index: true`) to `nextIndexName`.
7. Deletes each superseded old index.

---

## 7. Data Synchronization

### Synchronization Mechanisms Summary

| Trigger | Mechanism | Target | Consistency Model |
| :--- | :--- | :--- | :--- |
| Product Create / Update / Variant / Image / Review / Activate / Deactivate / SoftDelete / Restore | `ProductCommandExecutor` -> `ElasticsearchProductSynchronizer.SyncProductAsync` | Alias `northstar-products` (`Refresh.WaitFor`) | **Synchronous best-effort** after SQL commit |
| Startup (when `AutoIndexOnStartup = true` and alias missing or empty) | `ElasticsearchStartupHostedService` -> `ReindexAllAsync` | New versioned index + atomic alias swap | Full snapshot |
| Admin API (`POST /api/catalog/admin/products/reindex`) | `ReindexProductSearchHandler` -> `ReindexAllAsync` | New versioned index + atomic alias swap | Full snapshot |
| CLI (`dotnet run -- --reindex-products`) | `HostCommand.ReindexProductsAsync` -> `ReindexAllAsync` | New versioned index + atomic alias swap | Full snapshot |

### Identified Synchronization Gaps & Consequences

1. **No Outbox or Retry Queue for Failed Syncs:**
   `ProductCommandExecutor.SyncSearchSafelyAsync` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L109-L120)) catches any `Exception`, logs a warning, and returns success. If Elasticsearch is momentarily down or times out during a product edit, SQL Server has the new state while Elasticsearch retains stale data until that product is edited again or a full reindex runs.
2. **Brand & Category Mutations Do Not Sync Products:**
   `CatalogLookupCommandExecutor` ([CreateCatalogLookup.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/CreateCatalogLookup.cs#L29)) and `CategoryAdminService` do not inject or call `IProductSearchSynchronizer`. If a category or brand name is changed, denormalized `brandName` / `categoryName` fields in Elasticsearch remain stale.
3. **Cross-Module Inventory Stock Changes:**
   If the `Inventory` module reserves, releases, or adjusts stock without going through `ProductCommandExecutor`, `isInStock` in Elasticsearch is stale. For `GET /api/catalog/products`, `ProductsController.Browse` ([ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs#L30-L39)) mitigates this *if* `IAuthoritativeStockReader.IsAuthoritativeEnabled` is `true` by overwriting `IsInStock` after search.
4. **Static `_indexEnsured` Flag in `ElasticsearchProductSynchronizer`:**
   `private static volatile bool _indexEnsured;` ([ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs#L15)) is never reset. If the index/alias is deleted externally while the API process is running, subsequent `SyncProductAsync` calls skip `EnsureIndexAsync` and fail or auto-create an unmapped index if `action.auto_create_index` is enabled on the cluster.
5. **Distributed Cache Window:**
   `ProductCommandExecutor` invalidates Redis/HybridCache *after* `SyncSearchSafelyAsync` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L42-L43)), which is the right order—because `SyncProductAsync` uses `Refresh.WaitFor`, cache invalidation occurs only after the updated document is searchable.

---

## 8. Analyzers and Text Processing

### Building Blocks Defined in `CreateConfiguredIndexAsync`

In [ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L205-L245), the index defines:

* **Normalizer `lowercase_normalizer`:**
  * Filters: `["lowercase", "asciifolding"]` (no tokenizer—used on `keyword` fields: `sku`, `name.keyword`, `brandName.keyword`, `categoryName.keyword`, `sizes`, `colors`).
  * Converts `"NS-MENS-001"` -> `"ns-mens-001"` and `"Café"` -> `"cafe"` while keeping the entire string as a single exact token.
* **Token Filter `autocomplete_edge_ngram`:**
  * Type: `edge_ngram`, `min_gram: 2`, `max_gram: 20`.
  * Emits prefixes of length 2..20 from the start of each token.
* **Analyzer `product_text_analyzer`:**
  * Tokenizer: `standard` (splits on whitespace and punctuation).
  * Filters: `["lowercase", "asciifolding"]`.
  * **No stemmer** (e.g., `english` / `porter_stem`) and **no stop-word filter** are configured.
* **Analyzer `autocomplete_index_analyzer`:**
  * Tokenizer: `standard`.
  * Filters: `["lowercase", "asciifolding", "autocomplete_edge_ngram"]`.
* **Analyzer `autocomplete_search_analyzer`:**
  * Tokenizer: `standard`.
  * Filters: `["lowercase", "asciifolding"]` (does *not* apply `edge_ngram` at search time, preventing spurious matches on 2-character prefixes of long query words).

### Tokenization Example

Suppose a product has `Name = "Café Merino-Wool Jacket"` and `SKU = "NS-JKT-042"`:

| Field | Analyzer / Normalizer | Indexed Tokens |
| :--- | :--- | :--- |
| `name` | `product_text_analyzer` | `["cafe", "merino", "wool", "jacket"]` |
| `name.keyword` | `lowercase_normalizer` | `["cafe merino-wool jacket"]` |
| `name.autocomplete` | `autocomplete_index_analyzer` | `["ca", "caf", "cafe", "me", "mer", "meri", "merin", "merino", "wo", "woo", "wool", "ja", "jac", "jack", "jacke", "jacket"]` |
| `sku` | `lowercase_normalizer` | `["ns-jkt-042"]` |
| `sku.text` | `product_text_analyzer` | `["ns", "jkt", "042"]` |
| `sku.autocomplete` | `autocomplete_index_analyzer` | `["ns", "jk", "jkt", "04", "042"]` |

**Note on `sizes` and `colors`:** Because they are `keyword` fields with `lowercase_normalizer`, `"Extra Large"` is indexed as a single token `"extra large"`. Querying `"large"` via `multi_match` will match `"Large"` but will **not** match `"Extra Large"` unless `sizes` were also indexed as `text`.

---

## 9. Search Implementation

### End-to-End Search Request Flow

1. **HTTP Request:** Client calls `GET /api/catalog/products?search=wool+jacket&page=1&pageSize=20` or `GET /api/catalog/products/autocomplete?q=woo&limit=8`.
2. **Controller & Rate Limiting / Response Caching:** `ProductsController` ([ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs#L20-L55)) enforces `CatalogSearchRateLimit` (120 req/min in `appsettings.json`) and HTTP `ResponseCache` (60s for browse, 30s for autocomplete).
3. **MediatR Pipeline (Validation & Caching):**
   * `BrowseProducts` implements `ICacheableQuery` (`Catalog.ProductListing` policy: 2m Redis, 30s local L1, bypassed if `Page > 20`). On cache miss, `BrowseProductsHandler` runs.
   * `AutocompleteProducts` runs `AutocompleteProductsValidator` (`Query` max 200 chars, `Limit` 1..20) and `AutocompleteProductsHandler`.
4. **Search Service Invocation & Fallback:**
   Both handlers check `if (searchService is { IsEnabled: true })` and call `ElasticsearchProductSearchService`. If `null` is returned or a non-cancellation exception is thrown, they log a warning and execute `IProductReadRepository.ListAsync` against SQL Server.
5. **Elasticsearch Execution & Projection:**
   `ElasticsearchProductSearchService` uses `.Source(SourceFilter { Includes = ... })` to fetch only the 17 fields needed for `ProductSummaryDto` (excluding `description`, `effectivePrice`, `sizes`, `colors`) or the 8 fields needed for `ProductSuggestionDto`, and maps documents via `doc.ToSummaryDto()` / `doc.ToSuggestionDto()`.
6. **Authoritative Stock Overlay (Browse only):**
   In `ProductsController.Browse`, if `IAuthoritativeStockReader.IsAuthoritativeEnabled` is `true`, `IsInStock` is refreshed from the Inventory module before returning `200 OK`.

### Implemented vs. Unimplemented Query Features

* **Implemented:** `TermQuery`, `MatchQuery`, `MatchPhraseQuery`, `MatchPhrasePrefixQuery`, `MultiMatchQuery` (`BestFields`, `Fuzziness("AUTO")`, `PrefixLength = 1`, `MinimumShouldMatch`), `BoolQuery` (`must`, `should`, `filter`, `minimum_should_match`), `TrackTotalHits(true)`, `_source` filtering, `From`/`Size` pagination, multi-field `Sort`.
* **Not Implemented:** `RangeQuery`, `WildcardQuery`, `PrefixQuery` (standalone), `Highlight`, `Aggregations`, `SearchAfter` / `PIT` cursor pagination.

---

## 10. Query DSL Walkthrough

### 1. Browse & Search Query (`ElasticsearchProductSearchService.SearchAsync`)

**C# Implementation:** [ElasticsearchProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs#L52-L173).

**Representative JSON Query DSL** (for `Search = "wool jacket"`, `BrandId = null`, `CategoryId = null`, `IsFeatured = true`, `Page = 1`, `PageSize = 20`, default `Sort = CreatedAt`, `Descending = true`):

```json
POST /northstar-products/_search
{
  "from": 0,
  "size": 20,
  "track_total_hits": true,
  "_source": {
    "includes": [
      "id", "name", "sku", "basePrice", "discountPrice", "isActive",
      "isFeatured", "averageRating", "version", "brandId", "brandName",
      "categoryId", "categoryName", "createdAt", "deletedAt",
      "mainImageUrl", "isInStock"
    ]
  },
  "query": {
    "bool": {
      "filter": [
        { "term": { "isActive": true } },
        { "term": { "isFeatured": true } }
      ],
      "must": [
        {
          "bool": {
            "minimum_should_match": 1,
            "should": [
              {
                "term": {
                  "sku": { "value": "wool jacket", "boost": 25.0 }
                }
              },
              {
                "match": {
                  "sku.text": { "query": "wool jacket", "operator": "and", "boost": 15.0 }
                }
              },
              {
                "match_phrase": {
                  "name": { "query": "wool jacket", "slop": 1, "boost": 12.0 }
                }
              },
              {
                "multi_match": {
                  "query": "wool jacket",
                  "fields": [
                    "name^5", "brandName^3", "categoryName^3",
                    "description^1.5", "colors^2", "sizes^1.5"
                  ],
                  "type": "best_fields",
                  "fuzziness": "AUTO",
                  "prefix_length": 1,
                  "operator": "or",
                  "minimum_should_match": "75%",
                  "boost": 4.0
                }
              },
              {
                "multi_match": {
                  "query": "wool jacket",
                  "fields": [
                    "name.autocomplete^3", "sku.autocomplete^3",
                    "brandName.autocomplete^2", "categoryName.autocomplete^2"
                  ],
                  "type": "best_fields",
                  "operator": "and",
                  "boost": 3.0
                }
              }
            ]
          }
        }
      ]
    }
  },
  "sort": [
    { "_score": { "order": "desc" } },
    { "isFeatured": { "order": "desc" } },
    { "id": { "order": "asc" } }
  ]
}
```

**How Each Clause Behaves:**
* `filter`: Executed in filter context (cached by Elasticsearch, does **not** contribute to `_score`). Always requires `isActive: true`.
* `must` -> inner `bool.should` with `minimum_should_match: 1`:
  1. **Exact SKU (`boost: 25`):** Lowercased input compared against `sku` (`lowercase_normalizer`). Guarantees exact SKU lookups rank #1.
  2. **Strict Multi-Token SKU (`boost: 15`):** `operator: "and"` on `sku.text` prevents a partial prefix like `"NS-CLOTH"` from matching every product in the catalog.
  3. **Phrase Match on Name (`boost: 12`, `slop: 1`):** Rewards `"wool jacket"` or `"wool merino jacket"` appearing in order.
  4. **Typo-Tolerant `multi_match` (`boost: 4`):** `best_fields` takes the highest-scoring field per term; `fuzziness: "AUTO"` allows 1 edit for 3–5 char terms and 2 edits for 6+ char terms (`prefix_length: 1` requires the first character to match); `minimum_should_match: "75%"` ensures multi-word queries match most terms.
  5. **Edge-Ngram Autocomplete `multi_match` (`boost: 3`):** `operator: "and"` requires all query tokens to prefix-match in at least one autocomplete subfield.
* **Sorting (`BuildSort`, lines 252–287):**
  * If a search term is present AND caller kept the default `Sort = CreatedAt, Descending = true`, it ranks by `_score desc, isFeatured desc, id asc`.
  * If the caller explicitly chose another sort (e.g., `BasePrice asc`), it sorts by `basePrice asc, _score desc, id asc`.
  * If no search term is present, it omits `_score` and sorts by the chosen field (default `createdAt desc, id asc`).

### 2. Autocomplete Query (`ElasticsearchProductSearchService.AutocompleteAsync`)

**C# Implementation:** [ElasticsearchProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs#L175-L250).

```json
POST /northstar-products/_search
{
  "size": 8,
  "_source": {
    "includes": [
      "id", "name", "sku", "basePrice", "discountPrice",
      "brandName", "categoryName", "mainImageUrl"
    ]
  },
  "query": {
    "bool": {
      "filter": [
        { "term": { "isActive": true } }
      ],
      "minimum_should_match": 1,
      "should": [
        {
          "match_phrase_prefix": {
            "name": { "query": "merino ja", "boost": 8.0 }
          }
        },
        {
          "multi_match": {
            "query": "merino ja",
            "fields": [
              "name.autocomplete^5", "sku.autocomplete^4",
              "brandName.autocomplete^2", "categoryName.autocomplete^2"
            ],
            "type": "best_fields",
            "operator": "and",
            "boost": 4.0
          }
        },
        {
          "multi_match": {
            "query": "merino ja",
            "fields": ["name^3", "brandName^2", "categoryName^2", "sku.text^2"],
            "type": "best_fields",
            "fuzziness": "AUTO",
            "prefix_length": 1,
            "operator": "or",
            "boost": 2.0
          }
        }
      ]
    }
  },
  "sort": [
    { "_score": { "order": "desc" } },
    { "isFeatured": { "order": "desc" } },
    { "id": { "order": "asc" } }
  ]
}
```

**Note:** `AutocompleteAsync` clamps `limit` to `1..20`, does not set `track_total_hits: true` (total hit count is not needed for suggestions), and returns `[]` immediately if `query` is null/whitespace.

---

## 11. Practical Code Walkthrough

### Operation 1: Creating a Product and Syncing to Elasticsearch

1. **Entry:** `AdminProductsController.Create` ([AdminProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/AdminProductsController.cs#L74-L99)) sends `CreateProduct` via MediatR.
2. **Command Execution:** `CreateProductHandler` calls `ProductCommandExecutor.CreateAsync` ([ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs#L26-L57)).
3. **SQL Commit:** `repository.Add(result.Value)` + `await unitOfWork.CommitAsync(cancellationToken)`.
4. **Sync Call:** `await SyncSearchSafelyAsync(result.Value.Id.Value, "ProductCreated", cancellationToken)` calls `ElasticsearchProductSynchronizer.SyncProductAsync` ([ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs#L18-L55)).
5. **Index Check & Hydration:** Ensures alias exists, then `ProductSearchSource.GetActiveByIdAsync` loads the product + brand + category + main image + active variants.
6. **ES Write:** `client.IndexAsync(doc, idx => idx.Index(_options.IndexAlias).Id(productId.ToString("D")).Refresh(Refresh.WaitFor))`.
7. **Failure Path:** If `IndexAsync` returns `!IsValidResponse`, `ElasticsearchProductSynchronizer` logs a `Warning`. If `IndexAsync` throws an exception (e.g., timeout), `SyncSearchSafelyAsync` catches it and logs a `Warning`. In both cases, the HTTP `201 Created` response still succeeds.

### Operation 2: Searching Products with Fallback

1. **Entry:** `ProductsController.Browse` ([ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs#L27-L42)) sends `BrowseProducts(request.ToSearch())`.
2. **Cache Check:** MediatR `CachingBehavior` checks HybridCache/Redis using `CatalogCacheConventions.Keys.ProductListing(Search)`.
3. **Handler:** On cache miss, `BrowseProductsHandler.Handle` ([BrowseProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs#L29-L47)) checks `searchService is { IsEnabled: true }`.
4. **ES Query:** `ElasticsearchProductSearchService.SearchAsync` builds the `BoolQuery` + `SortOptions`, calls `client.SearchAsync<ProductSearchDocument>(...)`, and maps `response.Documents` to `PagedResult<ProductSummaryDto>`.
5. **Failure / Disabled Path:** If `SearchAsync` returns `null` (invalid ES HTTP status) or throws (e.g., connection refused), `BrowseProductsHandler` logs a `Warning` and executes `await reader.ListAsync(request.Search, ProductReadScope.Browse, null, cancellationToken)` on SQL Server.

### Operation 3: Zero-Downtime Reindex

1. **Entry:** `AdminProductsController.Reindex` ([AdminProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/AdminProductsController.cs#L47-L68)) sends `ReindexProductSearch`, or CLI `--reindex-products` calls `HostCommand.ReindexProductsAsync` ([HostCommand.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/Startup/HostCommand.cs#L113-L121)).
2. **Execution:** `ElasticsearchProductIndexer.ReindexAllAsync` ([ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L61-L172)) fetches all active products, creates `northstar-products-v{timestamp}`, bulk-indexes in batches of 200 with `Refresh.False`, refreshes once, atomically swaps the `northstar-products` alias via `POST /_aliases`, and deletes the old index.
3. **Failure Path:** If `CreateConfiguredIndexAsync`, a batch `BulkAsync` (`!IsValidResponse`), or the `POST /_aliases` swap fails, an `InvalidOperationException` is thrown **before** the alias is swapped or old indices are deleted—leaving live search unaffected on the old index.

---

## 12. Architecture Diagrams

### 1. Elasticsearch Integration Architecture

```mermaid
flowchart TB
    subgraph Host["NorthStarRebuilt Host"]
        PC["ProductsController"]
        APC["AdminProductsController"]
        HC["HostCommand (--reindex-products)"]
        ESHS["ElasticsearchStartupHostedService"]
        ESHC["ElasticsearchHealthCheck"]
    end

    subgraph App["NorthStar.Application.Catalog"]
        BPH["BrowseProductsHandler"]
        APH["AutocompleteProductsHandler"]
        PCE["ProductCommandExecutor"]
        RPSH["ReindexProductSearchHandler"]
    end

    subgraph Persist["NorthStar.Persistence.Catalog"]
        PRR["ProductReadRepository (SQL Fallback)"]
        PSS["ProductSearchSource"]
        DB[(SQL Server)]
    end

    subgraph Infra["NorthStar.Infrastructure.Catalog"]
        EPSS["ElasticsearchProductSearchService"]
        EPSY["ElasticsearchProductSynchronizer"]
        EPI["ElasticsearchProductIndexer"]
        ESC["ElasticsearchClient (Singleton)"]
    end

    ES[(Elasticsearch 8.17.4\nAlias: northstar-products)]

    PC --> BPH & APH
    APC --> PCE & RPSH
    HC --> EPI
    ESHS --> EPI
    ESHC --> ESC

    BPH & APH -->|Primary| EPSS
    BPH & APH -->|Fallback| PRR
    PCE -->|Post-Commit| EPSY
    RPSH --> EPI

    EPSS & EPSY & EPI --> ESC
    EPSY & EPI --> PSS
    PSS & PRR --> DB
    ESC -->|HTTP/JSON :9200| ES
```

### 2. Application-to-Elasticsearch Communication Flow

```mermaid
flowchart LR
    API["ASP.NET Core DI\n(ElasticsearchClient Singleton)"] -->|"HTTP/1.1 + BasicAuth\nTimeout: Clamp(RequestTimeoutSeconds, 2..60)s"| ES["Elasticsearch Node\n(http://127.0.0.1:9200 or http://elasticsearch:9200)"]
    ES -->|"Alias: northstar-products\n(is_write_index: true)"| IDX["Index: northstar-products-v1\n(1 Primary Shard, 0 Replicas)"]
    IDX -->|"Lucene Segments"| DISK[("northstar-es-data\nDocker Volume")]
```

### 3. Data Indexing Lifecycle (Single Product Mutation)

```mermaid
sequenceDiagram
    participant C as AdminProductsController
    participant E as ProductCommandExecutor
    participant SQL as SQL Server (CatalogDbContext)
    participant Sync as ElasticsearchProductSynchronizer
    participant Src as ProductSearchSource
    participant ES as Elasticsearch (northstar-products)

    C->>E: CreateAsync / ApplyAsync
    E->>SQL: Begin + Mutate + CommitAsync
    SQL-->>E: Committed (new RowVersion)
    E->>Sync: SyncProductAsync(productId)
    Sync->>Src: GetActiveByIdAsync(productId)
    alt Product is Active & Not Deleted
        Src-->>Sync: ProductIndexDocument
        Sync->>ES: PUT /northstar-products/_doc/{id}?refresh=wait_for
        ES-->>Sync: 200/201 (visible after refresh)
    else Product Inactive or Soft-Deleted
        Src-->>Sync: null
        Sync->>ES: DELETE /northstar-products/_doc/{id}?refresh=wait_for
        ES-->>Sync: 200 or 404
    end
    E->>E: CacheInvalidator.InvalidateProductAsync
    E-->>C: ProductMutationResult
```

### 4. Search Request Lifecycle

```mermaid
sequenceDiagram
    participant U as Client
    participant Ctrl as ProductsController
    participant Cache as HybridCache / Redis
    participant H as BrowseProductsHandler
    participant ES_Svc as ElasticsearchProductSearchService
    participant ES as Elasticsearch
    participant SQL as ProductReadRepository

    U->>Ctrl: GET /api/catalog/products?search=...
    Ctrl->>Cache: Check (Page <= 20)
    alt Cache Hit
        Cache-->>Ctrl: Cached PagedResult
    else Cache Miss
        Cache->>H: Handle(BrowseProducts)
        alt searchService.IsEnabled
            H->>ES_Svc: SearchAsync(search)
            ES_Svc->>ES: POST /northstar-products/_search
            alt Valid Response
                ES-->>ES_Svc: Hits + Total
                ES_Svc-->>H: PagedResult<ProductSummaryDto>
            else Invalid / Exception
                ES_Svc-->>H: null / throws
                H->>SQL: ListAsync (SQL Fallback)
                SQL-->>H: PagedResult<ProductSummaryDto>
            end
        else Disabled
            H->>SQL: ListAsync
            SQL-->>H: PagedResult<ProductSummaryDto>
        end
        H-->>Cache: Store & Return
    end
    Ctrl-->>U: 200 OK
```

### 5. Data Synchronization Lifecycle (Full Reindex)

```mermaid
sequenceDiagram
    participant Trigger as Admin API / CLI / Startup
    participant Idx as ElasticsearchProductIndexer
    participant Src as ProductSearchSource
    participant ES as Elasticsearch

    Trigger->>Idx: ReindexAllAsync
    Idx->>Src: GetAllActiveAsync()
    Src-->>Idx: List<ProductIndexDocument>
    Idx->>ES: GET /_alias/northstar-products
    Idx->>ES: PUT /northstar-products-v{timestamp} (settings + strict mappings)
    loop Batches of 200
        Idx->>ES: POST /_bulk (refresh=false)
    end
    Idx->>ES: POST /northstar-products-v{timestamp}/_refresh
    Idx->>ES: POST /_aliases (remove old, add new is_write_index=true)
    Idx->>ES: DELETE /{oldIndex}
    Idx-->>Trigger: ProductReindexResult
```

### 6. Startup Initialization Flow

```mermaid
flowchart TD
    Start["Host Starts"] --> Check{"Elasticsearch:Enabled\n&& AutoIndexOnStartup?"}
    Check -- No --> Done["Skip Startup Indexing"]
    Check -- Yes --> Alias{"Alias 'northstar-products'\nExists?"}
    Alias -- No --> Reindex["Run ReindexAllAsync()"]
    Alias -- Yes --> Count{"CountAsync == 0?"}
    Count -- Yes --> Reindex
    Count -- No --> Ready["Log Ready (DocumentCount)"]
    Reindex -->|Exception| Warn["Log Warning; SQL Fallback Active"]
    Alias -->|Exception| Warn
```

---

## 13. Performance Analysis

### 1. Confirmed Characteristics & Bottlenecks (Verified in Code/Config)
* **Unbounded Memory Load During `ReindexAllAsync`:** `ProductSearchSource.GetAllActiveAsync` ([ProductSearchSource.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs#L8-L12)) calls `.ToListAsync()` on all active products and `.ToListAsync()` on all active variants for those products in a single pass before chunking into batches of 200. For small/medium catalogs this is fast, but for 100k+ products it will allocate large in-memory collections.
* **Single-Node JVM Heap (`512m`) & Container Limit (`1200m`):** In [docker-compose.yml](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/docker-compose.yml#L112-L118), Elasticsearch runs with `-Xms512m -Xmx512m`. This is appropriate for local development, leaving ~688 MB for OS page cache (Lucene segments), but insufficient for large production catalogs.
* **`Refresh.WaitFor` on Single-Product Mutations:** `ElasticsearchProductSynchronizer` blocks each product write HTTP request for up to `1s` (the index `refresh_interval`) waiting for the Lucene refresh.
* **No `TrackTotalHits` Cap on Browse:** `SearchAsync` sets `TrackTotalHits(true)` ([ElasticsearchProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs#L152)), forcing exact hit counting beyond 10,000 matches.

### 2. Potential Risks
* **Deep Pagination (`from` + `size`):** `BrowseProductsValidator` / `ProductListQueryValidator` bounds `PageSize`, but if a caller requests a very high `Page` (e.g., `Page = 1000, PageSize = 20` -> `from = 19980`), Elasticsearch's default `index.max_result_window` (`10000`) will reject the query with HTTP `400`, triggering a silent fallback to SQL Server.
* **Expensive Autocomplete Clause:** `AutocompleteAsync` combines `match_phrase_prefix`, `edge_ngram` `multi_match`, and `Fuzziness("AUTO")` `multi_match` in a single `should` block. Under high concurrency without Redis caching (`AutocompleteProducts` does not implement `ICacheableQuery`), fuzzy expansion across 4 fields can increase CPU load.
* **Request Timeout Clamping Discrepancy:** `ElasticsearchOptionsValidator` allows `1..120` seconds, but `DependencyInjection.cs` silently clamps `RequestTimeoutSeconds` to `2..60`. In `appsettings.Development.json`, `RequestTimeoutSeconds` is `3`—tight if `ReindexAllAsync` or `Refresh.WaitFor` runs under load.

### 3. Recommended Optimizations (Not Currently Implemented)
* **Stream/Keyset-Paginate `GetAllActiveAsync`:** Process `ReindexAllAsync` in keyset-paginated SQL batches (e.g., 500 products at a time) to bound memory usage.
* **Implement `ICacheableQuery` on `AutocompleteProducts`:** Add short-lived distributed caching (similar to `BrowseProducts`) for common prefixes.
* **Add an Outbox / Background Reconciliation Worker:** Mirror the `OutboxPollIntervalSeconds` pattern already used in `Inventory`, `Orders`, and `Payments` so failed `SyncProductAsync` calls are retried automatically.
* **Cap `Page` or Use `search_after`:** Enforce a max page depth (`from + size <= 10000`) in validation or adopt `search_after` for deep catalog scrolling.

---

## 14. Troubleshooting Guide

> **Safety Legend:**
> * **[SAFE - READ ONLY]** commands only inspect state and never modify data.
> * **[MUTATING / DESTRUCTIVE]** commands alter indices, aliases, or documents—use with caution.

### 1. Elasticsearch Connection Failures / Unreachable Cluster
* **Symptoms:** Logs show `"Elasticsearch product search failed; falling back to SQL Server."` or `"Elasticsearch is currently unreachable; SQL fallback active."`; `/api/health` reports `elasticsearch: Degraded`.
* **Possible Causes:** Container not running, wrong `Elasticsearch:Url` (`127.0.0.1:9200` vs `elasticsearch:9200` in Docker), missing/wrong `ELASTIC_PASSWORD`, or `RequestTimeoutSeconds` too low.
* **Relevant Files:** [DependencyInjection.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/DependencyInjection.cs#L44-L57), [ElasticsearchOptions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs), [docker-compose.yml](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/docker-compose.yml#L98-L135).
* **Diagnostic Commands [SAFE - READ ONLY]:**
  ```bash
  curl -sf -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/_cluster/health?pretty"
  docker compose ps elasticsearch
  docker compose logs --tail=100 elasticsearch
  ```
* **Recommended Solution:** Start the container (`docker compose up -d elasticsearch`), verify `.env` `ELASTIC_PASSWORD` matches `Elasticsearch:Password`, and ensure `Url` matches the host network (`127.0.0.1:9200` for local `dotnet run`, `http://elasticsearch:9200` inside Docker).

### 2. Index or Alias Not Found (`index_not_found_exception`)
* **Symptoms:** Searches fail with HTTP `404` and fall back to SQL; `SyncProductAsync` fails if `_indexEnsured` is `true` after an external index deletion.
* **Relevant Files:** [ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L20-L59), [ElasticsearchHealthCheck.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs#L69-L92).
* **Diagnostic Commands [SAFE - READ ONLY]:**
  ```bash
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/_cat/aliases?v"
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/_cat/indices?v"
  ```
* **Recommended Solution [MUTATING]:** Trigger a full reindex via `POST /api/catalog/admin/products/reindex` or `dotnet run --project NorthStarRebuilt -- --reindex-products`.

### 3. Mapping Conflicts (`strict_dynamic_mapping_exception` or Type Mismatch)
* **Symptoms:** `SyncProductAsync` or `ReindexAllAsync` logs `strict_dynamic_mapping_exception` or `mapper_parsing_exception`.
* **Possible Causes:** A new property was added to `ProductSearchDocument` without updating `CreateConfiguredIndexAsync`, or an existing index has an older mapping.
* **Relevant Files:** [ProductSearchDocument.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ProductSearchDocument.cs), [ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs#L247-L330).
* **Diagnostic Commands [SAFE - READ ONLY]:**
  ```bash
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/northstar-products/_mapping?pretty"
  ```
* **Recommended Solution [MUTATING]:** Update `CreateConfiguredIndexAsync` to match `ProductSearchDocument`, then run `ReindexAllAsync` (which builds a new timestamped index with the updated mapping and swaps the alias).

### 4. Missing, Stale, or Incorrect Search Results
* **Symptoms:** Newly created/updated products don't appear, deactivated products still appear, or renamed brands/categories don't match.
* **Possible Causes:** `SyncProductAsync` failed and was swallowed as a warning; a Brand or Category was renamed (`CatalogLookupCommandExecutor` does not sync products); Redis `Catalog.ProductListing` cache (2 min TTL) is serving a pre-mutation response; `isActive` is `false`.
* **Diagnostic Commands [SAFE - READ ONLY]:**
  ```bash
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/northstar-products/_doc/{PRODUCT_GUID}?pretty"
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/northstar-products/_count?pretty"
  ```
* **Recommended Solution [MUTATING]:** Run `POST /api/catalog/admin/products/reindex` to reconcile all active products from SQL Server.

### 5. Cluster Health Yellow/Red or Shard Allocation Issues
* **Symptoms:** `/api/health` shows `status: Red` (`Degraded`), or cluster health is `Yellow` after changing `NumberOfReplicas > 0` on a single node.
* **Diagnostic Commands [SAFE - READ ONLY]:**
  ```bash
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/_cluster/allocation/explain?pretty"
  curl -s -u "elastic:${ELASTIC_PASSWORD}" "http://127.0.0.1:9200/_cat/shards?v"
  ```
* **Recommended Solution:** On single-node clusters, keep `Elasticsearch:NumberOfReplicas = 0`. Check disk space (`cluster.routing.allocation.disk.watermark`) if shards are unassigned.

---

## 15. Maintenance Guide

### Safe Routine Operations
* **Check document count & index health:** `GET /northstar-products/_count` and `GET /_cat/indices/northstar-products*?v`.
* **Test analyzer output [SAFE - READ ONLY]:**
  ```bash
  curl -s -u "elastic:${ELASTIC_PASSWORD}" -X POST "http://127.0.0.1:9200/northstar-products/_analyze?pretty" \
    -H "Content-Type: application/json" \
    -d '{"analyzer":"product_text_analyzer","text":"Café Merino-Wool Jacket"}'
  ```
* **Zero-downtime full reindex [MUTATING - SAFE FOR LIVE TRAFFIC]:**
  * Via API: `POST /api/catalog/admin/products/reindex` (requires `CatalogManage` permission).
  * Via CLI: `dotnet run --project NorthStarRebuilt -- --reindex-products`.

### Changing Mappings or Analyzers Safely
1. Edit `ProductSearchDocument` and `ElasticsearchProductIndexer.CreateConfiguredIndexAsync` in lockstep.
2. Deploy the application.
3. Run `ReindexAllAsync` (via API or CLI). Because `ReindexAllAsync` creates a brand-new `northstar-products-v{timestamp}` index, populates it, and atomically swaps the `northstar-products` alias before deleting the old index, live queries experience zero downtime.

---

## 16. Learning Roadmap

### Level 1 — Beginner
* **Focus:** Why NorthStarRebuilt uses Elasticsearch alongside SQL Server, how `BrowseProductsHandler` falls back to SQL, and how `appsettings.Development.json` / `docker-compose.yml` enable it.
* **Key Files:** `ElasticsearchOptions.cs`, `BrowseProducts.cs`, `docker-compose.yml`.

### Level 2 — Intermediate
* **Focus:** Explicit mappings (`text` vs `keyword`, `dynamic: "strict"`), custom analyzers (`product_text_analyzer`, `autocomplete_index_analyzer`), `ProductCommandExecutor` -> `ElasticsearchProductSynchronizer` sync flow, and `BoolQuery` (`must` vs `filter` vs `should`).
* **Key Files:** `ProductSearchDocument.cs`, `ElasticsearchProductIndexer.cs`, `ElasticsearchProductSynchronizer.cs`, `ElasticsearchProductSearchService.cs`.

### Level 3 — Advanced
* **Focus:** Lucene segments, `Refresh.WaitFor` vs `Refresh.False`, atomic `_aliases` swaps during `ReindexAllAsync`, synchronization gaps (no outbox, brand/category denormalization), deep pagination limits (`10,000`), and JVM heap/page-cache sizing.
* **Key Files:** `ElasticsearchProductIndexer.cs`, `ProductSearchSource.cs`, `ElasticsearchHealthCheck.cs`.

---

## 17. Glossary of Elasticsearch Terminology

* **Alias:** A virtual name (`northstar-products`) pointing to one or more physical indices, enabling zero-downtime reindexing.
* **Analyzer:** A pipeline (character filters -> tokenizer -> token filters) that converts `text` fields into searchable tokens.
* **Bulk API (`_bulk`):** An endpoint that executes many index/delete operations in a single HTTP request.
* **Filter Context:** Query clauses (like `bool.filter`) that test yes/no inclusion without calculating relevance `_score` and are aggressively cached.
* **Inverted Index:** A Lucene data structure mapping each term to the list of documents containing it.
* **Keyword Field:** An un-tokenized string field (optionally processed by a `normalizer`) used for exact matching and sorting.
* **Mapping:** The schema defining field names, types, analyzers, and `dynamic` behavior (`strict` in NorthStarRebuilt).
* **Near Real-Time (NRT):** The delay (governed by `refresh_interval`, `1s` here) between indexing a document and its appearance in search results.
* **Normalizer:** Like an analyzer for `keyword` fields, without a tokenizer (e.g., `lowercase_normalizer`).
* **Primary / Replica Shard:** The underlying Lucene index partitions (`1` primary, `0` replicas in NorthStarRebuilt).
* **Query Context:** Query clauses (like `bool.must` and `bool.should`) that compute a BM25 `_score` for relevance ranking.
* **Refresh:** Opening a new Lucene `IndexReader` on newly written segments so documents become searchable.
* **Translog:** Write-ahead log on disk ensuring durability of un-flushed documents.

---

## 18. Complete Project File Reference

| File Path | Primary Symbols | Responsibility | Called By | Calls | ES Interaction |
| :--- | :--- | :--- | :--- | :--- | :--- |
| [NorthStar.Infrastructure.Catalog.csproj](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/NorthStar.Infrastructure.Catalog.csproj) | `PackageReference` | Declares `Elastic.Clients.Elasticsearch` `8.17.4` | Build system | — | Client SDK dependency |
| [DependencyInjection.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/DependencyInjection.cs) | `AddCatalogInfrastructure`, `AddElasticsearchCatalogSearch` | Registers ES client, services, hosted service, health check | `ModuleRegistrationExtensions` | `ElasticsearchOptionsValidator` | Configures `ElasticsearchClient` singleton |
| [ElasticsearchOptions.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs) | `ElasticsearchOptions`, `ElasticsearchOptionsValidator` | Strongly-typed config & startup validation | DI Options system | — | Holds URL, auth, alias, shards, replicas |
| [ProductSearchDocument.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ProductSearchDocument.cs) | `ProductSearchDocument`, `FromSource`, `ToSummaryDto`, `ToSuggestionDto` | ES document model & DTO mapping | Indexer, Synchronizer, SearchService | — | Serialized/deserialized JSON doc |
| [ElasticsearchProductIndexer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs) | `EnsureIndexAsync`, `ReindexAllAsync`, `CreateConfiguredIndexAsync` | Index/mapping creation, bulk reindex, atomic alias swap | StartupHostedService, Synchronizer, ReindexHandler, HostCommand | `IProductSearchSource`, `ElasticsearchClient` | `PUT /{index}`, `POST /_aliases`, `POST /_bulk`, `POST /_refresh`, `DELETE /{old}` |
| [ElasticsearchProductSynchronizer.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs) | `SyncProductAsync`, `DeleteProductAsync` | Post-commit single-product upsert/delete | `ProductCommandExecutor` | `IProductSearchIndexer`, `IProductSearchSource`, `ElasticsearchClient` | `PUT /{alias}/_doc/{id}?refresh=wait_for`, `DELETE /{alias}/_doc/{id}?refresh=wait_for` |
| [ElasticsearchProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs) | `SearchAsync`, `AutocompleteAsync`, `BuildSort` | Constructs & executes Query DSL for browse & autocomplete | `BrowseProductsHandler`, `AutocompleteProductsHandler` | `ElasticsearchClient` | `POST /{alias}/_search` |
| [ElasticsearchHealthCheck.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs) | `ElasticsearchHealthCheck`, `ElasticsearchStartupHostedService` | Cluster health probe (`Degraded` on failure) & startup auto-index | ASP.NET HealthChecks, .NET Host | `ElasticsearchClient`, `IProductSearchIndexer` | `GET /_cluster/health`, `HEAD /_alias/{alias}`, `_count` |
| [IProductSearchService.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Abstractions/IProductSearchService.cs) | `IProductSearchService`, `IProductSearchSynchronizer`, `NullProductSearchSynchronizer`, `IProductSearchIndexer`, `IProductSearchSource` | Application-layer search ports & DTOs | Application handlers & Infrastructure | — | Abstraction boundary |
| [BrowseProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs) | `BrowseProducts`, `BrowseProductsHandler` | Cached product browse with ES primary + SQL fallback | `ProductsController.Browse` | `IProductSearchService`, `IProductReadRepository` | Indirect via `IProductSearchService` |
| [AutocompleteProducts.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Queries/AutocompleteProducts.cs) | `AutocompleteProducts`, `AutocompleteProductsHandler` | Product autocomplete with ES primary + SQL fallback | `ProductsController.Autocomplete` | `IProductSearchService`, `IProductReadRepository` | Indirect via `IProductSearchService` |
| [ReindexProductSearch.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ReindexProductSearch.cs) | `ReindexProductSearch`, `ReindexProductSearchHandler` | MediatR command for admin reindex | `AdminProductsController.Reindex` | `IProductSearchIndexer` | Indirect via `IProductSearchIndexer` |
| [ProductCommandExecutor.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs) | `CreateAsync`, `ApplyAsync`, `SyncSearchSafelyAsync` | Commits SQL writes, triggers best-effort ES sync, invalidates cache | All 17 product command handlers | `IProductSearchSynchronizer`, `ICatalogCacheInvalidator` | Indirect via `IProductSearchSynchronizer` |
| [ProductSearchSource.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs) | `GetAllActiveAsync`, `GetActiveByIdAsync` | Hydrates active, non-deleted products + variants from SQL | `ElasticsearchProductIndexer`, `ElasticsearchProductSynchronizer` | `CatalogDbContext` | Supplies source records for ES |
| [ProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/ProductsController.cs) | `Browse`, `Autocomplete` | Public HTTP endpoints with rate limiting & response cache | HTTP clients | MediatR `ISender`, `IAuthoritativeStockReader` | Indirect via MediatR |
| [AdminProductsController.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog/Controllers/AdminProductsController.cs) | `Reindex` | Admin `POST /api/catalog/admin/products/reindex` + audit | Admin clients | MediatR `ISender`, `IAuditWriter` | Indirect via MediatR |
| [HostCommand.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/Startup/HostCommand.cs) | `ReindexProductsAsync` | CLI `--reindex-products` command | `Program.Main` | `IProductSearchIndexer` | Indirect via `IProductSearchIndexer` |
| [docker-compose.yml](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/docker-compose.yml) | `elasticsearch`, `elasticsearch-init`, `kibana`, `api` | Local containerized ES `8.17.4` + Kibana stack | Docker Compose | — | Hosts ES node on `:9200` |
| [appsettings.json](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/appsettings.json) / [appsettings.Development.json](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStarRebuilt/appsettings.Development.json) | `Elasticsearch` section | Default (`Enabled: false`) and Dev (`Enabled: true`) config | `WebApplication.CreateBuilder` | — | Configures ES client |

---

## Investigation Limitations

* **Runtime Cluster Inspection:** No live Elasticsearch container was queried during this documentation pass; all cluster, mapping, and query behaviors are verified directly from the repository source code and `docker-compose.yml`.
* **Automated Test Coverage:** All test factories in the repository (e.g., [CatalogApiFactory.cs](file:///d:/SD%20projects/server-side/NorthStarRebuiltAPI&UI/NorthStarRebuilt/NorthStar.Api.Catalog.Tests/CatalogApiFactory.cs#L73-L104)) explicitly set `Elasticsearch:Enabled = false`, and `NorthStar.Infrastructure.Catalog.Tests` contains no unit or integration tests targeting the `Search/` classes.
