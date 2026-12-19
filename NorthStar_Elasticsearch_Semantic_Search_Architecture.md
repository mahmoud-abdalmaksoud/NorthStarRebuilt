# NorthStarRebuilt — Elasticsearch Semantic & Hybrid Search Architecture

> **Document Scope & Grounding**
> This technical specification and implementation report covers the production-grade **Semantic & Hybrid Product Search** architecture designed and implemented in `NorthStarRebuilt`. Every file path, class name, mapping field, licensing boundary, benchmark figure, and configuration key is grounded directly in the actual repository (`ASP.NET Core / .NET 10`, `Elasticsearch 8.17.4`, `Elastic.Clients.Elasticsearch 8.17.4`, SQL Server, and Redis/HybridCache).

---

## Table of Contents

1. [Existing Search Architecture Assessment](#1-existing-search-architecture-assessment)
2. [Semantic Search Architecture](#2-semantic-search-architecture)
3. [Elasticsearch Mapping Design](#3-elasticsearch-mapping-design)
4. [Embedding Model Comparison & Selection](#4-embedding-model-comparison--selection)
5. [Hybrid Search Strategy & Licensing Analysis](#5-hybrid-search-strategy--licensing-analysis)
6. [Query Processing Pipeline Design](#6-query-processing-pipeline-design)
7. [Embedding Generation & Synchronization Lifecycle](#7-embedding-generation--synchronization-lifecycle)
8. [Failure Handling & 3-Tier Fallback Strategy](#8-failure-handling--3-tier-fallback-strategy)
9. [Zero-Downtime Migration & Reindexing Plan](#9-zero-downtime-migration--reindexing-plan)
10. [Performance, Memory & Cost Analysis](#10-performance-memory--cost-analysis)
11. [Testing & Information Retrieval Evaluation Strategy](#11-testing--information-retrieval-evaluation-strategy)
12. [Detailed Implementation Roadmap](#12-detailed-implementation-roadmap)
13. [Modified and Newly Created Files](#13-modified-and-newly-created-files)
14. [Complete Technical Reference](#14-complete-technical-reference)
15. [Deployment & Configuration Instructions](#15-deployment--configuration-instructions)

---

## 1. Existing Search Architecture Assessment

Before introducing semantic capabilities, the existing `NorthStarRebuilt` Catalog search stack was audited end-to-end across Domain, Application, Persistence, Infrastructure, API, Caching, and Docker Compose:

| Component | Repository Path | Current Role & Verified Behavior |
|---|---|---|
| **Public Search API** | `NorthStar.Api.Catalog/Controllers/ProductsController.cs` | Exposes `GET /api/catalog/products` (`[ResponseCache(Duration = 60)]`, rate-limited) and `GET /api/catalog/products/autocomplete` (`Duration = 30`). Overlays authoritative stock when enabled. |
| **Application Read Flow** | `NorthStar.Application.Catalog/Products/Queries/BrowseProducts.cs`, `AutocompleteProducts.cs` | `BrowseProducts` implements `ICacheableQuery` (HybridCache L1 `30s` + Redis L2 `2m`, capped at `Page <= 20`). Dispatches to `IProductSearchService`, falling back to `IProductReadRepository.ListAsync` (SQL Server `ProductSearchRanking`) if disabled, `null`, or throwing. |
| **Elasticsearch Client & Search** | `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs` | Uses `Elastic.Clients.Elasticsearch 8.17.4`. Combines exact `sku` (`^25`), `sku.text` (`^15`), `name` `MatchPhraseQuery` (`^12`), typo-tolerant `MultiMatchQuery` (`Fuzziness = AUTO`, `MinimumShouldMatch = 75%`, `^4`), and edge N-gram `*.autocomplete` (`^3`). Explicitly restricts `_source` via `SummarySourceFields`. |
| **Index Management** | `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs` | Uses write alias `northstar-products` over timestamped versioned indices (`northstar-products-v*`), `dynamic: "strict"`, custom `product_text_analyzer` (`standard` + `lowercase` + `asciifolding`), `autocomplete_index_analyzer` (`edge_ngram` 2–20). |
| **Synchronization** | `NorthStar.Application.Catalog/Products/Commands/ProductCommandExecutor.cs`, `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs` | SQL Server commits first via `CatalogUnitOfWork`; post-commit `SyncSearchSafelyAsync` calls `SyncProductAsync` (`IndexAsync` with `Refresh.WaitFor`), then invalidates Redis cache. |
| **SQL Read Projection** | `NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs` | Projects active `Products` joined with `Brands`, `Categories`, primary `ProductImages`, and active `ProductVariants` (`isInStock`, distinct `Sizes`, distinct `Colors`). |
| **Docker Runtime** | `docker-compose.yml` | Runs `docker.elastic.co/elasticsearch/elasticsearch:8.17.4` (single-node, **Basic Free License**), `xpack.ml.enabled: "false"`, `ES_JAVA_OPTS: "-Xms512m -Xmx512m"`, `mem_limit: 1200m`. |

### Critical Constraints Identified from the Existing Codebase

1. **Strict Dynamic Mapping (`dynamic: "strict"`)**: Writing any unmapped field (`embedding`, `embeddingModel`, etc.) into a legacy index fails with `strict_dynamic_mapping_exception`. Alias-based versioned reindexing is mandatory.
2. **Elasticsearch Basic License & Container RAM (`1200m`)**: Server-side `rrf` retriever (`rank.rrf`), `_inference` API, ELSER (`sparse_vector`/`semantic_text`), and ES-hosted ML rerankers require **Platinum/Enterprise licenses + `xpack.ml.enabled: true` + multi-GB ML nodes**, returning HTTP `403` on the existing Basic cluster.
3. **Zero-Migration EF Invariant**: `NorthStar.Infrastructure.Catalog.Tests/InfrastructureTests.cs` enforces exact EF migration history and `HasPendingModelChanges() == false`. Designing embedding generation and self-healing backfill without altering SQL tables preserves complete schema stability.
4. **Autocomplete Latency Protection**: `AutocompleteAsync` serves keystroke-by-keystroke suggestions; it must remain **lexical-only** (`<20 ms`) and never invoke an embedding model.

---

## 2. Semantic Search Architecture

```mermaid
flowchart TD
    Client["Storefront Client (EN / AR / Mixed)"] --> API["ProductsController.Browse (GET /api/catalog/products)"]
    API --> Cache["HybridCache (L1 30s / Redis L2 2m)"]
    Cache -->|Miss| Handler["BrowseProductsHandler (MediatR)"]
    Handler --> ESService["ElasticsearchProductSearchService"]

    subgraph QueryPipeline["Query Processing & Hybrid Search"]
        ESService --> Analyzer["SearchQueryAnalyzer (EN/AR Rule-Based <0.5ms)"]
        Analyzer -->|SKU or No Query| LexOnly["Lexical-Only ES Search"]
        Analyzer -->|Natural Language| EmbCache["CachedQueryEmbeddingService (L1 5m / Redis 24h)"]
        EmbCache -->|Cache Miss| Provider["IEmbeddingProvider (OpenAiCompatible / Ollama + Circuit Breaker)"]
        Provider -->|Timeout / Error / Open| LexOnly
        EmbCache -->|Vector Ready| MSearch["Single ES _msearch Round-Trip"]
        MSearch --> Sub1["Sub-Query 1: Lexical BM25 + Phrase + Fuzzy + Filters"]
        MSearch --> Sub2["Sub-Query 2: kNN dense_vector (int8_hnsw) + Pre-Filters + Model Guard"]
        Sub1 --> RRF["HybridRankFusion (Weighted RRF + SKU Pin + Color Alignment)"]
        Sub2 --> RRF
    end

    ESService -->|ES Down / Invalid| SQLFallback["ProductReadRepository.ListAsync (SQL Server Fallback)"]
    RRF --> DTO["PagedResult<ProductSummaryDto>"]
    LexOnly --> DTO
    SQLFallback --> DTO
```

### Core Architectural Principles

- **Augment, Never Replace**: Existing BM25, exact SKU (`^25`), phrase (`^12`), fuzzy (`AUTO`), edge N-gram autocomplete, sorting, pagination, and SQL fallback are preserved untouched.
- **SQL Server Remains Source of Truth**: Embedding API latency, rate limits, or downtime can **never** fail or delay product creation or modification.
- **Provider-Agnostic**: Applications depend only on `IEmbeddingProvider` (`NorthStar.Application.Catalog.Abstractions`), decoupled from OpenAI, Ollama, Azure OpenAI, or Hugging Face TEI HTTP wire formats.
- **Zero-Downtime Compatibility**: Hybrid search works seamlessly even against a pre-migration index without `embedding` mapped (the lexical sub-search in `_msearch` succeeds while the kNN sub-search degrades gracefully).

---

## 3. Elasticsearch Mapping Design

The versioned index template in `ElasticsearchProductIndexer.BuildIndexDefinition()` preserves every existing lexical analyzer (`product_text_analyzer`, `autocomplete_index_analyzer`, `autocomplete_search_analyzer`, `lowercase_normalizer`) and adds five fields under `dynamic: "strict"`:

```json
{
  "mappings": {
    "dynamic": "strict",
    "properties": {
      "parentCategoryName": {
        "type": "text",
        "analyzer": "product_text_analyzer",
        "fields": {
          "keyword": { "type": "keyword", "normalizer": "lowercase_normalizer" }
        }
      },
      "embedding": {
        "type": "dense_vector",
        "dims": 1024,
        "index": true,
        "similarity": "cosine",
        "index_options": {
          "type": "int8_hnsw",
          "m": 16,
          "ef_construction": 100
        }
      },
      "embeddingModel": { "type": "keyword" },
      "embeddingContentHash": { "type": "keyword", "index": false },
      "embeddedAt": { "type": "date" }
    }
  }
}
```

### Mapping Parameter Rationale

| Parameter | Chosen Default | Rationale |
|---|---|---|
| `dims` | `1024` (configurable `64..4096`) | Optimal balance across OpenAI `text-embedding-3-small`/`large` (MRL truncation), Cohere `embed-multilingual-v3.0` (`1024`), and self-hosted `BAAI/bge-m3` (`1024`). |
| `similarity` | `cosine` (configurable `dot_product`, `l2_norm`) | Safe regardless of whether an embedding provider returns unit-normalized vectors. When `dot_product` is configured, `ProductEmbeddingTextBuilder.ValidateAndPrepareVector` enforces L2 unit normalization automatically. |
| `index_options.type` | `int8_hnsw` (configurable `bbq_hnsw`, `hnsw`) | 8-bit scalar quantization reduces HNSW off-heap RAM by **~4×** compared to `float32` `hnsw` with negligible recall loss—critical for the existing `1200m` Docker memory limit. `bbq_hnsw` (up to 32× compression) is supported for catalogs exceeding 100K+ SKUs. |
| `m` / `ef_construction` | `16` / `100` | Elasticsearch 8.17 recommended defaults balancing recall, index build time, and graph memory. |
| `embeddingModel` | `keyword` (e.g. `"text-embedding-3-small:1024"`) | Mandatory pre-filter inside every `KnnQuery` so vectors from different models/dimensions are never compared during rolling upgrades. |
| `embeddingContentHash` | `keyword` (`index: false`) | SHA-256 fingerprint of `{modelVersionKey}|{canonicalDocumentText}` enabling zero-cost vector preservation when only price/stock/image/rating changes. |
| `_source` exclusion | Handled via `SummarySourceFields` | `ElasticsearchProductSearchService` explicitly projects only summary DTO fields + `colors`, ensuring 1024-float vectors (~4–8 KB JSON per doc) are **never** serialized in search responses. |

---

## 4. Embedding Architecture & Model Comparison

### Structured Text Representation (`ProductEmbeddingTextBuilder`)

Product embeddings are constructed from semantically meaningful fields only, formatted as a labeled natural-language passage:

```text
Product: {Name}. Category: {ParentCategoryName} > {CategoryName}. Brand: {BrandName}. Colors: {Colors}. Description: {NormalizedDescription}
```

| Field | Included in Embedding? | Reasoning |
|---|---|---|
| `Name` | **Yes (first)** | Highest semantic signal; placing first aligns with transformer positional attention. |
| `ParentCategoryName > CategoryName` | **Yes** | Supplies product taxonomy (`Outerwear > Jackets`, `Eveningwear`) critical for intent queries. |
| `BrandName` | **Yes** | Captures brand style/positioning while exact brand filtering remains available via `brandId`. |
| `Colors` | **Yes** | Enables natural-language aesthetic queries (`"elegant black dress"`, `"فستان أسود"`). |
| `Description` | **Yes** | Carries materials (`"smooth satin blend"`, `"wool twill"`), season, audience, and occasion context. |
| `SKU` / `VariantSKU` | **No** | Arbitrary alphanumeric codes add vector noise; exact match is handled by `sku` (`^25`) & SKU fast-path. |
| `BasePrice` / `DiscountPrice` / `EffectivePrice` | **No** | Numeric budgets must be enforced via exact ES `range` filter, never fuzzy similarity. |
| `IsInStock` / `StockQuantity` | **No** | Volatile inventory state; excluding it avoids wasted re-embedding calls on every checkout/restock. |
| `Sizes`, `AverageRating`, `IsFeatured`, `Version`, `MainImageUrl` | **No** | Structured/operational metadata handled by filters, sorting, and DTO projection. |

### Normalization & Multilingual Support (English + Arabic)

1. **Unicode NFKC normalization** and whitespace collapsing.
2. **Arabic diacritic (tashkeel `U+064B–U+065F`, `U+0670`) and tatweel (`U+0640`) stripping** so `"فُسْتَانٌ أَسْوَدُ"` and `"فستان أسود"` produce identical tokens and cache keys.
3. **Asymmetric model prefix support**: `QueryPrefix` / `DocumentPrefix` (e.g., `"query: "` / `"passage: "` for `intfloat/multilingual-e5-*`).
4. **Cross-lingual retrieval**: Multilingual embedding models map English product descriptions and Arabic customer queries (and mixed Arabic-English queries like `"black فستان للمناسبات"`) into one shared semantic vector space.

### Verified Embedding Model Comparison

| Model | Hosting | Dimensions (MRL) | Verified API Pricing (per 1M tokens) | Context Window | English / Arabic Strength | Best Fit for NorthStarRebuilt |
|---|---|---|---|---|---|---|
| **OpenAI `text-embedding-3-small`** | Cloud API | 512–1536 (rec: **1024**) | **$0.02** ($0.01 Batch) | 8,192 | Strong EN / Good MSA AR | **Recommended Cloud Default** — lowest cost, low latency, MRL flexible |
| **OpenAI `text-embedding-3-large`** | Cloud API | 256–3072 (rec: **1024**) | **$0.13** ($0.065 Batch) | 8,192 | Very Strong EN / Strong MSA AR | Cloud upgrade when higher multilingual recall justifies 6.5× cost |
| **Cohere `embed-multilingual-v3.0`** | Cloud API | **1024** (fixed) | **$0.10** | 512 | Strong EN / **Very Strong AR** (100+ langs) | Strong commercial Arabic cross-lingual option |
| **Cohere `embed-v4.0`** | Cloud API | 256 / 512 / 1024 / **1536** | **$0.12** (text) | 128,000 | Enterprise multilingual + multimodal | Future image+text catalog search |
| **Google `gemini-embedding-001`** | Cloud API | 768 / 1536 / **3072** | **$0.15** (free dev tier) | 2,048 | **Top-tier** EN & AR on MTEB Multilingual | Highest quality managed multilingual API |
| **`BAAI/bge-m3`** (Ollama / HF TEI) | **Self-Hosted Docker** | **1024** | **$0 API** (compute only) | 8,192 | **Top-tier** EN & AR, 100+ langs | **Recommended Self-Hosted / Private Default** (Docker `--profile semantic`) |
| **`intfloat/multilingual-e5-small`** | **Self-Hosted Docker** | **384** | **$0 API** (CPU-friendly) | 512 | Good EN & AR (requires `query:`/`passage:`) | Lowest RAM/CPU footprint on CPU-only hosts |

> **Recommendation**: Use **`OpenAiCompatible` + `text-embedding-3-small` (1024 dims)** for zero-ops cloud deployments, or **`Ollama` + `BAAI/bge-m3` (1024 dims)** via the included Docker Compose `semantic` profile for zero API spend, strong Arabic retrieval, and strict data privacy. Both require zero code changes—only environment variables.

---

## 5. Hybrid Search Strategy & Licensing Analysis

### Elasticsearch 8.17.4 Feature & License Compatibility Matrix

| Capability | ES 8.17.4 Basic (Free) | ES 8.17.4 Enterprise / Platinum | Status in NorthStarRebuilt |
|---|---|---|---|
| `dense_vector` (`int8_hnsw`, `bbq_hnsw`, `hnsw`) | **Yes** | Yes | **Implemented** |
| `KnnQuery` with pre-filtering (`Filter`, `Similarity`, `k`, `NumCandidates`) | **Yes** | Yes | **Implemented** |
| Multi-Search (`_msearch` / `MultiSearchAsync`) | **Yes** | Yes | **Implemented** |
| Exact Vector Similarity (`script_score`) | **Yes** | Yes | Optional for <5K catalogs |
| Server-side `rrf` / `linear` Retriever (`rank.rrf`) | **No (HTTP 403)** | Yes | Replaced by **Client-Side Weighted RRF** |
| `_inference` API, ELSER (`sparse_vector`), ES ML Reranker | **No (`xpack.ml` + Paid)** | Yes | Out of scope on Basic / 1.2 GB container |

### Fusion Strategy Comparison

| Strategy | Scale-Invariant? | Basic License? | Explicit-Sort Safe? | Verdict |
|---|---|---|---|---|
| **Linear Weighted Score Sum** (`α·BM25 + β·cosine`) | No — BM25 is unbounded $[0, \infty)$ while cosine $\in [0, 1]$ | Yes | Partial | Brittle across query lengths and boosts |
| **Server-Side ES RRF Retriever** | Yes | **No (Enterprise only)** | Restricted | Blocked by Basic license |
| **Two-Stage Cross-Encoder Reranking** | Yes | External host required | Adds 80–250 ms | Future P2 optimization for top-20 |
| **Client-Side Weighted RRF over Single `_msearch`** | **Yes** | **Yes (100% Free)** | **Yes (Hybrid Sorted Path)** | **Selected & Implemented** |

### Implemented Hybrid Ranking Formula (`HybridRankFusion`)

For relevance-sorted searches within `FusionWindowSize` (default `100`), a **single HTTP `_msearch`** executes both lexical retrieval and pre-filtered kNN retrieval in parallel on Elasticsearch:

$$\text{RRF}(d) = \frac{w_{\text{lex}}}{k + r_{\text{lex}}(d)} + \frac{w_{\text{sem}}}{k + r_{\text{sem}}(d)} + \mathbb{I}_{\text{color}}(d)\cdot \frac{0.15\cdot \max(w_{\text{lex}}, w_{\text{sem}})}{k + 1}$$

- Default tuning: $k = 60$, $w_{\text{lex}} = 1.0$, $w_{\text{sem}} = 0.85$, `MinSimilarity = 0.55`.
- **Exact SKU Pinning**: Documents matching `sku` exactly are pinned ahead of non-SKU semantic hits.
- **Explicit Non-Relevance Sorting & Deep Pagination**: When the caller requests an explicit sort (`BasePrice`, `AverageRating`, `Name`, `SKU`, `CreatedAt ASC`) or paginates past `FusionWindowSize`, `ExecuteHybridSortedSearchAsync` executes a single filtered `bool` query (`should: [lexicalBool, knnQuery]`, `minimum_should_match: 1`) so Elasticsearch sorts and paginates the full matched set accurately.

---

## 6. Query Processing Pipeline Design

`SearchQueryAnalyzer` implements a **deterministic, rule-based parser (<0.5 ms, zero LLM dependency)**:

1. **Normalize & Script Detection**: NFKC normalization, Arabic diacritic/tatweel removal, Arabic-Indic digit conversion (`٠-٩` → `0-9`), and script classification (`English`, `Arabic`, `Mixed`, `Unknown`).
2. **SKU Fast-Path**: Regex detection of structured codes (`NS-CLOTH-001`, `SKU-1234`) bypasses embedding generation completely and routes straight to lexical search.
3. **Conservative Structured Constraint Extraction** (EN + AR):
   - **Price ceiling**: `"under $100"`, `"below 500"`, `"less than 1000 egp"`, `"اقل من 500"`, `"تحت ١٠٠٠"` → mandatory `effectivePrice <= val` `NumberRangeQuery`.
   - **Price floor**: `"over $50"`, `"above 300"`, `"اكثر من 300"`, `"فوق 500"` → mandatory `effectivePrice >= val` `NumberRangeQuery`.
   - **Price range**: `"between 200 and 500"`, `"بين 200 و 500"` → mandatory `effectivePrice` `[low, high]`.
   - **Availability**: `"in stock"`, `"available"`, `"متوفر"`, `"متاح"` → mandatory `isInStock: true`.
   - **Color alignment hint**: EN/AR color lexicon (`black`/`أسود`, `navy`/`كحلي`, `olive`/`زيتوني`, `burgundy`/`نبيتي`, etc.) → soft relevance boost (prioritizes matching colors without causing zero results when color only appears in description).
   - **Constraint stripping**: Extracted price/availability clauses are stripped from `SemanticQuery` so the embedding focuses purely on product semantics.
4. **Explicit Parameter Precedence**: Explicit API query parameters (`brandId`, `categoryId`, `isFeatured`, `minPrice`, `maxPrice`, `inStockOnly`, `color`) **always** take precedence over extracted natural-language hints and are enforced in both Elasticsearch (lexical + kNN pre-filter) and SQL Server fallback (`ProductReadRepository`).

---

## 7. Embedding Generation & Synchronization Lifecycle

```mermaid
sequenceDiagram
    participant Admin as AdminProductsController
    participant Exec as ProductCommandExecutor
    participant SQL as SQL Server (Source of Truth)
    participant Sync as ElasticsearchProductSynchronizer
    participant ES as Elasticsearch (northstar-products)
    participant Q as ProductEmbeddingQueue (Channel)
    participant Worker as ProductEmbeddingBackgroundService
    participant Emb as IEmbeddingProvider

    Admin->>Exec: Create / Update Product
    Exec->>SQL: Commit Transaction (RowVersion)
    Exec->>Sync: SyncProductAsync(productId)
    Sync->>SQL: GetActiveByIdAsync(productId)
    alt Semantic Content Hash Unchanged (price/stock/image edit)
        Sync->>ES: POST /_update/{id} (lexical fields only — vector preserved!)
    else New Product or Semantic Text Changed
        Sync->>ES: PUT /_doc/{id}?refresh=wait_for (immediately lexically searchable)
        Sync->>Q: TryEnqueue(productId) [non-blocking, deduplicated]
        Worker->>Q: Read micro-batch (up to 32 IDs)
        Worker->>SQL: Hydrate authoritative ProductIndexDocument
        Worker->>Emb: GenerateBatchEmbeddingsAsync (retries + circuit breaker)
        Worker->>ES: POST /_bulk update (embedding, embeddingModel, hash, embeddedAt)
    end
```

### Lifecycle Guarantees

- **Non-blocking Writes**: Product creation/updates never wait for or fail due to external embedding API calls.
- **Cost Control via Content Hashing**: Updating price, discount, stock, images, rating, or featured flag leaves `embeddingContentHash` identical and triggers a partial lexical `_update`—**0 embedding API calls**.
- **Self-Healing Recovery Sweep**: Every `BackfillPollIntervalSeconds` (default `60s`), `ProductEmbeddingBackfillProcessor.BackfillMissingOrStaleAsync` queries Elasticsearch for active documents where `embedding` is missing OR `embeddingModel != configuredModelVersionKey`, hydrates from SQL Server, and backfills them in batches. This guarantees convergence after process crashes, channel drops, embedding API outages, or model upgrades.
- **Outbox Roadmap Alignment**: Integrates cleanly with the Catalog Transactional Outbox design documented in `NorthStar_SQLServer_Elasticsearch_Data_Consistency_Architecture_Audit.md`—when the Catalog outbox worker is introduced, it simply calls `IProductSearchSynchronizer.SyncProductAsync`, which automatically preserves hashes and enqueues vector updates.

---

## 8. Failure Handling & 3-Tier Fallback Strategy

| Tier | Trigger Condition | Active Search Path | User Impact |
|---|---|---|---|
| **Tier 1 — Hybrid (Optimal)** | `Elasticsearch:Enabled = true`, `SemanticSearch:Enabled = true`, vector ready, index has `dense_vector` | Single `_msearch` (Lexical + pre-filtered kNN) + Weighted RRF | Full semantic + lexical relevance |
| **Tier 2 — Lexical Elasticsearch** | `SemanticSearch:Enabled = false`, SKU query, provider timeout (`1500 ms`), HTTP 429/5xx, circuit breaker OPEN, or legacy index missing `embedding` | Existing BM25 + phrase + fuzzy + edge N-gram ES search (with all structured filters) | Seamless lexical results; zero errors |
| **Tier 3 — SQL Server Fallback** | `Elasticsearch:Enabled = false`, ES unreachable, HTTP 5xx, or invalid ES response | `ProductReadRepository.ListAsync` (EF Core + `ProductSearchRanking` + price/stock/color filters) | Continuous availability |

### Specific Edge-Case Matrix

| Failure Mode | System Behavior |
|---|---|
| Embedding provider unreachable / slow | Query calls fail fast at `QueryTimeoutMilliseconds` (`1500 ms`); after `5` consecutive failures `EmbeddingCircuitBreaker` opens for `30 s`, short-circuiting immediately to Tier 2 Lexical search. |
| Provider returns wrong dimensions or NaN/zero vector | `ValidateAndPrepareVector` rejects malformed vectors before indexing or querying; never corrupts HNSW graph. |
| Partial embedding coverage during backfill | Documents without `embedding` still appear via Lexical Sub-Query 1; embedded documents benefit from both sub-queries. |
| Model upgrade / dimension mismatch | `KnnQuery` pre-filters on `embeddingModel == currentModelVersionKey`; stale vectors are ignored until replaced by reindex or periodic backfill sweep. |
| Query embedding cache (Redis) unavailable | `CachedQueryEmbeddingService` catches cache errors and falls back to direct provider call; failed vectors are never cached. |

---

## 9. Zero-Downtime Migration & Reindexing Plan

To migrate an existing live lexical index (`northstar-products-v1`) to the semantic-enabled mapping without downtime:

1. **Deploy code with `SemanticSearch:Enabled = false`** (or enabled with new mapping ready). Existing queries continue serving cleanly off the current alias (`northstar-products`).
2. **Trigger zero-downtime reindex** via `POST /api/catalog/admin/products/reindex` or CLI `dotnet run --project NorthStarRebuilt -- --reindex-products`:
   - `ElasticsearchProductIndexer.ReindexAllAsync` creates a new timestamped index `northstar-products-v{yyyyMMddHHmmss}` with the `dense_vector` (`int8_hnsw`) mapping.
   - **Vector Reuse**: Any existing documents in the current alias with matching `(Id, embeddingModel, embeddingContentHash)` copy their existing vectors directly—avoiding redundant API charges.
   - Missing/changed products are embedded in controlled batches (`BatchSize = 32`) with retry/backoff. Transient embedding failures do not abort lexical indexing; the background sweep completes any remaining vectors.
   - Documents are bulk-indexed (`200`/batch) and refreshed.
   - **Atomic Alias Swap**: A single `POST /_aliases` call removes the old index from `northstar-products` and adds the new index with `is_write_index: true`.
3. **Rollback Retention**: Because `Elasticsearch:RetainPreviousIndexOnReindex` defaults to `true`, the immediately previous index stays detached in Elasticsearch for instant atomic rollback (`POST /_aliases` swap back) while older superseded indices are cleaned up.
4. **Concurrent Write Protection**: Product writes arriving during the reindex window land on the old write index; for high-write production catalogs, follow the alias swap with a quick incremental sync of products with `UpdatedAt >= reindexStartUtc` (or pair with the Catalog Transactional Outbox).
5. **Validate Vector Coverage**: Query `GET /northstar-products/_count` with `{"query":{"exists":{"field":"embedding"}}}` and confirm coverage equals active product count, then verify `/health/ready` reports `semanticEnabled: true` and `embeddingCircuitOpen: false`.

---

## 10. Performance, Memory & Cost Analysis

### Latency Budget (Target SLOs)

| Path | Target p50 | Target p95 | Notes |
|---|---|---|---|
| **Plain Browse (no query)** | `< 15 ms` | `< 35 ms` | Zero embedding overhead; cached in L1/L2 HybridCache |
| **Autocomplete** | `< 10 ms` | `< 25 ms` | Lexical-only edge N-gram + prefix |
| **Hybrid Search — Query Cache Hit (L1/Redis)** | `< 20 ms` | `< 45 ms` | `<1 ms` cached vector + 1 ES `_msearch` round-trip |
| **Hybrid Search — Query Cache Miss (Cloud API)** | `80–160 ms` | `< 350 ms` | Hard capped by `QueryTimeoutMilliseconds = 1500 ms` |
| **Hybrid Search — Query Cache Miss (Local Ollama CPU/GPU)** | `15–60 ms` (GPU) / `80–200 ms` (CPU) | `< 400 ms` | Zero external network hop |

### Elasticsearch Vector Memory Estimation (`dims = 1024`, `m = 16`)

Using Elasticsearch's off-heap HNSW memory sizing guidance:

| Catalog Size | `hnsw` (`float32`, ~4.3 KB/doc) | **`int8_hnsw` (Default, ~1.2 KB/doc)** | `bbq_hnsw` (~0.3 KB/doc) | Fits 1200 MB Docker Container? |
|---|---|---|---|---|
| **1,000 products** | ~4.3 MB | **~1.2 MB** | ~0.3 MB | Easily (both) |
| **10,000 products** | ~43 MB | **~12 MB** | ~3 MB | Easily (`int8_hnsw`) |
| **100,000 products** | ~430 MB | **~120 MB** | ~30 MB | Yes (`int8_hnsw` / `bbq_hnsw`) |
| **500,000 products** | ~2.15 GB | **~600 MB** | ~150 MB | Recommend `bbq_hnsw` + 4 GB ES node |

### API Cost Modeling (Cloud OpenAI `text-embedding-3-small` @ $0.02 / 1M tokens)

Assuming ~80 tokens per product document and ~10 tokens per customer query with 70% HybridCache query-embedding hit rate:

| Workload | Token Volume | Estimated Cost |
|---|---|---|
| Initial embed of **1,000 products** | 80,000 tokens | **$0.0016** (< 1 cent) |
| Initial embed of **100,000 products** | 8,000,000 tokens | **$0.16** ($0.08 Batch API) |
| **1,000,000 monthly searches** (70% Redis cache hit → 300K misses) | 3,000,000 tokens | **$0.06 / month** |
| **Self-hosted `BAAI/bge-m3` (Ollama)** | Any volume | **$0 API cost** |

---

## 11. Testing & Information Retrieval Evaluation Strategy

### Automated Test Coverage

| Test Suite | Location | Verified Scope |
|---|---|---|
| **Semantic Unit Tests** | `NorthStar.Infrastructure.Catalog.Tests/SemanticSearchTests.cs` | Options validation, structured text builder & operational-field exclusion, content-hash stability, Arabic diacritic normalization, vector validation & L2 normalization, EN/AR/Mixed query analyzer & explicit filter precedence, Weighted RRF + SKU pinning + color boost, OpenAI & Ollama HTTP protocol + retry + circuit breaker, HybridCache query vector caching, ES `dense_vector` mapping JSON, strict DI scope validation. |
| **IR Evaluation Benchmark** | `NorthStar.Infrastructure.Catalog.Tests/SearchEvaluationTests.cs` | 14-query benchmark dataset across exact name, exact SKU, partial prefix, natural-language winter/summer/walking/party/gym/gift intents, Arabic queries, mixed EN+AR query, and price/availability-constrained queries measuring Precision@5, Recall@5, MRR, NDCG@5, and Zero-Result Rate. |
| **Application & Validation Tests** | `NorthStar.Application.Catalog.Tests/QueryTests.cs` | Scope routing, paging validation, and new `MinPrice`/`MaxPrice` filter validation. |
| **Infrastructure & Caching Tests** | `NorthStar.Infrastructure.Catalog.Tests/InfrastructureTests.cs`, `NorthStar.Infrastructure.Caching.Tests/CachingConfigurationAndKeyTests.cs`, `NorthStar.Api.Catalog.Tests/HttpContractTests.cs` | Backward compatibility of EF migrations, health readiness checks, Redis cache keys, and HTTP route contracts. |

### Observed Benchmark Comparison (`SearchEvaluationTests` — 14-Query NorthStar Dataset)

| Search Configuration | Precision@5 | Recall@5 | MRR | NDCG@5 | Zero-Result Rate |
|---|---:|---:|---:|---:|---:|
| **1. Lexical-Only** | `0.071` | `0.262` | `0.286` | `0.269` | `71.4%` |
| **2. Semantic-Only** | `0.286` | `0.929` | `0.929` | `0.929` | `7.1%` |
| **3. Hybrid Search (Weighted RRF + Query Analyzer)** | **`0.300`** | **`1.000`** | **`1.000`** | **`1.000`** | **`0.0%`** |

> **Key Takeaway**: Lexical-only fails on cross-lingual Arabic queries and intent-based natural-language queries (71.4% zero-result rate on this intent-heavy suite). Semantic-only misses exact alphanumeric SKU lookups (`NS-CLOTH-005`). **Hybrid Search (Weighted RRF + SKU fast-path + deterministic constraint extraction)** achieves **1.000 Recall@5, 1.000 MRR, 1.000 NDCG@5, and 0.0% zero results** while enforcing 100% of price and availability constraints.
>
> *Production Benchmarking Guidance*: Before tuning `MinSimilarity`, `LexicalWeight`, or `SemanticWeight` in production, run a 100–200 query golden dataset exported from real storefront search logs (including top zero-result queries) against a staging index populated with the chosen production embedding model, and track p50/p95 latency + NDCG@10.

---

## 12. Detailed Implementation Roadmap

| Phase | Deliverable | Status |
|---|---|---|
| **Phase 1** | Strongly typed `SemanticSearchOptions`, `IEmbeddingProvider` abstraction, optional backward-compatible explicit filters (`MinPrice`, `MaxPrice`, `InStockOnly`, `Color`), `ParentCategoryName` projection | **Completed** |
| **Phase 2** | `ProductEmbeddingTextBuilder` (EN/AR normalization + SHA-256 hash), `EmbeddingCircuitBreaker`, `OpenAiCompatibleEmbeddingProvider`, `OllamaEmbeddingProvider`, `CachedQueryEmbeddingService` | **Completed** |
| **Phase 3** | `dense_vector` (`int8_hnsw`) ES mapping, vector-reusing zero-downtime `ElasticsearchProductIndexer` with rollback retention, hash-preserving `ElasticsearchProductSynchronizer`, `ProductEmbeddingBackgroundService` + self-healing sweep | **Completed** |
| **Phase 4** | Deterministic EN/AR `SearchQueryAnalyzer`, `HybridRankFusion` (Weighted RRF + SKU pinning + color alignment), single-round-trip `_msearch` hybrid search + 3-tier fallback in `ElasticsearchProductSearchService` | **Completed** |
| **Phase 5** | Unit tests, offline IR evaluation harness, Docker Compose `semantic` profile (`ollama`), complete architecture documentation | **Completed** |
| **Phase 6 (Future Production Hardening)** | Pair with Catalog SQL Transactional Outbox (`NorthStar_SQLServer_Elasticsearch_Data_Consistency_Architecture_Audit.md`), OpenTelemetry search latency/recall dashboards, optional cross-encoder reranker for top-20 results | Planned |

---

## 13. Modified and Newly Created Files

### Newly Created Files

- `NorthStar.Application.Catalog/Abstractions/IEmbeddingProvider.cs` — Provider-agnostic embedding interface, `EmbeddingInputKind`, and `NullEmbeddingProvider`.
- `NorthStar.Infrastructure.Catalog/Search/SemanticSearchOptions.cs` — Strongly typed configuration & `IValidateOptions<SemanticSearchOptions>` startup validator.
- `NorthStar.Infrastructure.Catalog/Search/ProductEmbeddingTextBuilder.cs` — Structured product/query text builder, EN/AR normalization, SHA-256 content hashing, vector validation & L2 normalization.
- `NorthStar.Infrastructure.Catalog/Search/EmbeddingCircuitBreaker.cs` — Thread-safe circuit breaker protecting search latency from provider outages.
- `NorthStar.Infrastructure.Catalog/Search/HttpEmbeddingProviders.cs` — Resilient `HttpEmbeddingProviderBase`, `OpenAiCompatibleEmbeddingProvider` (`/v1/embeddings`), and `OllamaEmbeddingProvider` (`/api/embed`).
- `NorthStar.Infrastructure.Catalog/Search/CachedQueryEmbeddingService.cs` — HybridCache (L1 + Redis L2) query embedding cache wrapper.
- `NorthStar.Infrastructure.Catalog/Search/ProductEmbeddingBackgroundService.cs` — Bounded deduplicating `Channel<Guid>` queue, batch `ProductEmbeddingBackfillProcessor`, and periodic missing/stale vector self-healing worker.
- `NorthStar.Infrastructure.Catalog/Search/SearchQueryAnalyzer.cs` — Sub-millisecond deterministic EN/AR query parser (price, availability, color, script, SKU fast-path).
- `NorthStar.Infrastructure.Catalog/Search/HybridRankFusion.cs` — Scale-invariant Weighted RRF engine with SKU pinning and color-alignment tie-breaking.
- `NorthStar.Infrastructure.Catalog.Tests/SemanticSearchTests.cs` — Comprehensive unit tests covering all semantic components, providers, circuit breaker, caching, mapping, and DI.
- `NorthStar.Infrastructure.Catalog.Tests/SearchEvaluationTests.cs` — Objective IR evaluation benchmark (Precision@5, Recall@5, MRR, NDCG@5, Zero-Result Rate).
- `NorthStar_Elasticsearch_Semantic_Search_Architecture.md` — This complete architectural and operational reference.

### Modified Files

- `NorthStar.Application.Catalog/Abstractions/IProductSearchService.cs` — Added optional `ParentCategoryName` to `ProductIndexDocument` and optional `EmbeddedCount`/`EmbeddingFailedCount` to `ProductReindexResult`.
- `NorthStar.Application.Catalog/Products/Queries/ReadContracts.cs` — Added backward-compatible optional filters (`MinPrice`, `MaxPrice`, `InStockOnly`, `Color`) to `ProductSearch`.
- `NorthStar.Application.Catalog/Products/Queries/QueryValidation.cs` — Added FluentValidation rules for price bounds and color length.
- `NorthStar.Application.Catalog/Caching/CatalogCacheConventions.cs` — Added `Catalog.QueryEmbedding` policy & key builder; updated `ProductListing` key to vary by new optional filters.
- `NorthStar.Api.Catalog/Contracts/ProductListRequest.cs` — Exposed optional `minPrice`, `maxPrice`, `inStockOnly`, `color` query string parameters.
- `NorthStar.Persistence.Catalog/ReadModel/ProductSearchSource.cs` — Added `ParentCategoryName` left join (zero schema changes).
- `NorthStar.Persistence.Catalog/ReadModel/ProductReadRepository.cs` — Applied `MinPrice`, `MaxPrice`, `InStockOnly`, and `Color` in SQL Server fallback.
- `NorthStar.Infrastructure.Catalog/NorthStar.Infrastructure.Catalog.csproj` — Added `InternalsVisibleTo` for `NorthStar.Infrastructure.Catalog.Tests`.
- `NorthStar.Infrastructure.Catalog/DependencyInjection.cs` — Wired `SemanticSearchOptions`, `IHttpClientFactory`, `IEmbeddingProvider`, `CachedQueryEmbeddingService`, `ProductEmbeddingQueue`, `ProductEmbeddingBackfillProcessor`, and `ProductEmbeddingBackgroundService`.
- `NorthStar.Infrastructure.Catalog/Search/ElasticsearchOptions.cs` — Added `RetainPreviousIndexOnReindex = true`.
- `NorthStar.Infrastructure.Catalog/Search/ProductSearchDocument.cs` — Added `ParentCategoryName`, `Embedding`, `EmbeddingModel`, `EmbeddingContentHash`, and `EmbeddedAt` with `JsonIgnoreCondition.WhenWritingNull`.
- `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductIndexer.cs` — Added `dense_vector` (`int8_hnsw`) mapping, batch embedding generation, existing-vector reuse on reindex, and rollback index retention.
- `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSynchronizer.cs` — Added content-hash check to preserve vectors via partial lexical updates and non-blocking async embedding queueing.
- `NorthStar.Infrastructure.Catalog/Search/ElasticsearchProductSearchService.cs` — Upgraded to Hybrid Search (`_msearch` + Weighted RRF + hybrid sorted path + query constraint extraction + 3-tier fallback).
- `NorthStar.Infrastructure.Catalog/Search/ElasticsearchHealthCheck.cs` — Added semantic search status & circuit-breaker diagnostics to health check metadata.
- `NorthStar.Application.Catalog.Tests/QueryTests.cs` — Added validation tests for optional price bounds.
- `NorthStarRebuilt/appsettings.json`, `NorthStarRebuilt/appsettings.Development.json`, `.env.example`, `docker-compose.yml` — Added `SemanticSearch` configuration, `Catalog.QueryEmbedding` cache policy, env vars, and optional `ollama` service under `--profile semantic`.

---

## 14. Complete Technical Reference

### Public API Query Contract (`GET /api/catalog/products`)

All existing query parameters remain 100% backward compatible. New optional parameters:

| Query Parameter | Type | Default | Behavior |
|---|---|---|---|
| `search` | `string?` (max 200) | `null` | Natural-language English/Arabic/Mixed query, keyword, or exact SKU |
| `minPrice` | `decimal?` (`>= 0`) | `null` | Mandatory lower bound on `effectivePrice` (overrides any extracted price hint) |
| `maxPrice` | `decimal?` (`>= minPrice`) | `null` | Mandatory upper bound on `effectivePrice` (overrides any extracted price hint) |
| `inStockOnly` | `bool?` | `null` | Mandatory filter on `isInStock == true` |
| `color` | `string?` (max 50) | `null` | Mandatory filter on variant `colors` (case-insensitive normalized) |

Response contract remains unchanged: `PagedResult<ProductSummaryDto>`.

### Configuration Reference (`SemanticSearch` Section)

| Setting | Default | Description |
|---|---|---|
| `Enabled` | `false` | Master switch for semantic/hybrid search (safe opt-in) |
| `Provider` | `OpenAiCompatible` | `OpenAiCompatible` (`/v1/embeddings`) or `Ollama` (`/api/embed`) |
| `BaseUrl` | `https://api.openai.com/v1` | Base endpoint URL of embedding service |
| `ApiKey` | `null` | Secret API key via env var `SemanticSearch__ApiKey` (never commit) |
| `Model` | `text-embedding-3-small` | Model ID (`text-embedding-3-small`, `bge-m3`, etc.) |
| `Dimensions` | `1024` | Vector dimensionality (must match ES `dense_vector.dims`) |
| `SendDimensionsParameter` | `true` | Sends `"dimensions"` on OpenAI-compatible requests (set `false` for Ollama/fixed-dim models) |
| `Similarity` | `cosine` | `cosine`, `dot_product`, or `l2_norm` |
| `VectorIndexType` | `int8_hnsw` | `int8_hnsw` (4× RAM savings), `bbq_hnsw` (32×), or `hnsw` |
| `QueryTimeoutMilliseconds` | `1500` | Strict timeout for live search query embedding calls |
| `RrfK` / `LexicalWeight` / `SemanticWeight` | `60` / `1.0` / `0.85` | Weighted Reciprocal Rank Fusion tuning |
| `MinSimilarity` | `0.55` | Cosine similarity floor blocking irrelevant semantic tail hits |
| `EnableQueryConstraintExtraction` | `true` | Enables deterministic EN/AR price/stock/color/SKU analyzer |
| `EnableQueryEmbeddingCache` | `true` | Caches normalized query vectors in HybridCache (24h Redis / 5m L1) |
| `EnableBackgroundEmbeddingWorker` | `true` | Runs async queue consumer & periodic missing-vector backfill sweep |

---

## 15. Deployment & Configuration Instructions

### Option A: Cloud Deployment (OpenAI `text-embedding-3-small` @ 1024 dims)

1. Set secrets in `.env` or your production secret manager (never commit `.env`):
   ```env
   SEMANTIC_SEARCH_ENABLED=true
   SEMANTIC_SEARCH_PROVIDER=OpenAiCompatible
   SEMANTIC_SEARCH_BASE_URL=https://api.openai.com/v1
   SEMANTIC_SEARCH_MODEL=text-embedding-3-small
   SEMANTIC_SEARCH_DIMENSIONS=1024
   SEMANTIC_SEARCH_API_KEY=sk-YOUR_OPENAI_KEY
   ```
2. Start or deploy the stack:
   ```powershell
   docker compose up -d --build
   ```
3. Perform zero-downtime reindex to create the vector-mapped index and populate embeddings:
   ```powershell
   dotnet run --project NorthStarRebuilt -- --reindex-products
   # Or via authenticated Admin API:
   # POST /api/catalog/admin/products/reindex
   ```

### Option B: Self-Hosted Private Deployment (Docker Ollama + `BAAI/bge-m3`, $0 API Cost)

1. Configure `.env`:
   ```env
   SEMANTIC_SEARCH_ENABLED=true
   SEMANTIC_SEARCH_PROVIDER=Ollama
   SEMANTIC_SEARCH_BASE_URL=http://ollama:11434
   SEMANTIC_SEARCH_MODEL=bge-m3
   SEMANTIC_SEARCH_DIMENSIONS=1024
   SEMANTIC_SEARCH_API_KEY=
   ```
2. Start the stack with the `semantic` profile and pull `bge-m3` once:
   ```powershell
   docker compose --profile semantic up -d --build
   docker exec northstar-ollama ollama pull bge-m3
   ```
3. Trigger zero-downtime reindexing:
   ```powershell
   dotnet run --project NorthStarRebuilt -- --reindex-products
   ```

### Verification Checklist

- Check health readiness: `GET /api/health` → confirm `elasticsearch` entry reports `semanticEnabled: true`, expected `embeddingModel`, and `embeddingCircuitOpen: false`.
- Test hybrid natural-language queries:
  - `GET /api/catalog/products?search=Warm+clothes+for+winter`
  - `GET /api/catalog/products?search=Elegant+black+dress+for+parties`
  - `GET /api/catalog/products?search=فستان+أسود+للسهرات`
  - `GET /api/catalog/products?search=Comfortable+shoes+under+1000`
- Test exact SKU fast-path:
  - `GET /api/catalog/products?search=NS-CLOTH-001`
- Test graceful fallback: temporarily point `SemanticSearch__BaseUrl` to an unreachable port and confirm searches return HTTP `200` via lexical Elasticsearch search with zero user-facing errors.

---

## 16. Live Google Gemini Activation & Verification Log (`gemini-embedding-2:768`)

- **Activated Provider:** `GoogleGeminiEmbeddingProvider` (`Provider = "Google"`, `Model = "gemini-embedding-2"`, `Dimensions = 768`, `Similarity = "cosine"`, `VectorIndexType = "int8_hnsw"`, `MinSimilarity = 0.48`, `QueryTimeoutMilliseconds = 4000`) in `NorthStarRebuilt/appsettings.Development.json`.
- **Credential Binding:** `SEMANTIC_SEARCH_API_KEY` resolved from `.NET User Secrets` (`NorthStarRebuilt-Catalog-Development`) via `PostConfigure<SemanticSearchOptions>` and transmitted strictly in the `x-goog-api-key` HTTP header.
- **Live Index Migration:** Zero-downtime alias swap from `northstar-products-v20261215174555` (retained detached for rollback) to `northstar-products-v20261218220435` (`northstar-products` write alias).
- **Real Embedding Coverage:** **99 / 99 active products (100%)** embedded via 5 controlled `:batchEmbedContents` batches (`20+20+20+20+19`, `0` failures, `19.47 s` end-to-end).
- **Verified Live Storefront & Integration Suites:** **125 / 125 tests passing** (including 3 live Google Gemini + Elasticsearch 8.17.4 integration tests covering English, Arabic, Mixed EN/AR, Exact SKU, Price/Availability/Color constraints, invalid-key lexical fallback, and content-hash preservation).

