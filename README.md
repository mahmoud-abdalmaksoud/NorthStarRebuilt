# NorthStarRebuilt

[![CI](https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt/actions/workflows/ci.yml)
[![Security Analysis](https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt/actions/workflows/security.yml/badge.svg?branch=master)](https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt/actions/workflows/security.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](global.json)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Enterprise-grade **e-commerce REST API** built as a **.NET 10 Modular Monolith** (`NorthStarRebuilt.slnx` — 65 projects: 40 production + 25 test projects, 9 EF Core `DbContext`s). Designed with strict architectural boundaries, transactional outbox workflows, defense-in-depth security controls, hybrid lexical/semantic product search, and reproducible CI/CD validation.

> **Repository Scope Note:** Despite the parent workspace folder name (`NorthStarRebuiltAPI&UI`), this repository contains the backend REST API, persistence/infrastructure modules, Docker stack, scripts, and automated tests. No frontend UI application is present in this repository.

---

## Table of Contents

- [Project Overview](#project-overview)
- [Key Features](#key-features)
- [Technology Stack](#technology-stack)
- [System Architecture](#system-architecture)
  - [Module Breakdown](#module-breakdown)
  - [API Surface Overview](#api-surface-overview)
  - [Request & Middleware Pipeline](#request--middleware-pipeline)
- [Repository Structure](#repository-structure)
- [Prerequisites](#prerequisites)
- [Installation and Setup](#installation-and-setup)
  - [Option A: Full Containerized Stack (Docker Compose)](#option-a-full-containerized-stack-docker-compose)
  - [Option B: Local .NET Host + Backing Services](#option-b-local-net-host--backing-services)
- [Configuration and Environment Variables](#configuration-and-environment-variables)
- [Running the Application](#running-the-application)
  - [Host CLI Commands (Migrations, Provisioning, Reindexing)](#host-cli-commands-migrations-provisioning-reindexing)
  - [Health Check Endpoints](#health-check-endpoints)
- [Testing Strategy](#testing-strategy)
- [CI/CD Pipeline](#cicd-pipeline)
- [Security](#security)
- [Development Workflow](#development-workflow)
- [Troubleshooting](#troubleshooting)
- [Roadmap](#roadmap)
- [Contributing](#contributing)
- [License](#license)
- [Maintainers and Acknowledgments](#maintainers-and-acknowledgments)

---

## Project Overview

**NorthStarRebuilt** provides the backend services for a full-featured online retail platform. Rather than splitting early into distributed microservices, it organizes domain logic into **8 isolated vertical modules** hosted within a single ASP.NET Core application (`NorthStarRebuilt`).

- **Primary purpose:** Deliver a secure, maintainable, observable, and testable commerce API covering identity, catalog discovery, carts, wishlists, inventory reservations, checkout/orders, payments, and administrative operations.
- **Problem addressed:** Prevents coupling and schema sprawl common in monolithic APIs by isolating each module into clean layers (`Api`, `Application`, `Domain`, `Infrastructure`, `Persistence`) with dedicated EF Core `DbContext`s and explicit contracts.
- **Intended users:** Backend engineers, DevOps/platform engineers, security reviewers, QA automation engineers, and frontend/mobile client developers consuming the OpenAPI/REST surface.

---

## Key Features

- **Modular Monolith with 8 Bounded Contexts:** Admin, Auth, Cart, Catalog, Inventory, Orders, Payments, and Wishlist — each with independent migrations and clean-layer separation.
- **Dual-Audience Identity & RBAC:** Separate Customer (`NorthStar.Client`) and Staff (`NorthStar.Admin`) JWT bearer authentication, refresh token lifecycle, TOTP MFA enforcement, fresh-MFA window checks, and administrative audit logging.
- **Hybrid Product Search (Optional):** Lexical Elasticsearch (`8.17.4`) combined with vector semantic search (Google Gemini `gemini-embedding-2`, OpenAI-compatible APIs, or local Ollama `bge-m3`), `int8_hnsw` vector indexing, Reciprocal Rank Fusion (RRF), circuit breaking, and query embedding caching.
- **Two-Tier Caching:** `Microsoft.Extensions.Caching.Hybrid` (L1 in-memory + L2 Redis `8-alpine`) with per-policy expirations for product details, listings, reviews, categories, brands, and query embeddings.
- **Transactional Reliability:** Dedicated background outbox/retention workers for Inventory, Orders, Payments, Audit logs, Application logs, Refresh Tokens, and Catalog search indexing.
- **Pluggable Payments:** Defaults to a `Simulated` payment gateway for safe local development, with an optional **Stripe** integration (`Stripe.net` `53.2.0`) supporting Checkout Sessions and signed webhook verification.
- **Structured Observability & Redaction:** Serilog console and SQL Server logging sinks, correlation ID propagation, sensitive-data log masking/redaction, and cached database health probes.
- **Supply-Chain & Runtime Hardening:** Pinned `.NET 10` SDK (`global.json`), locked NuGet restores (`--locked-mode`), package source mapping (`NuGet.config`), `NuGetAudit` failing builds on High/Critical advisories (`NU1903`, `NU1904`), Kestrel limits, security headers, CORS policies, rate limiting, and non-root Docker execution.

---

## Technology Stack

| Category | Technologies (Repository-Verified) |
| :--- | :--- |
| **Language** | C# (targeting `net10.0`, nullable reference types & implicit usings enabled) |
| **Runtime & SDK** | `.NET 10.0` (SDK pinned in [`global.json`](global.json) to `10.0.405`, `rollForward: latestFeature`) |
| **Web Framework** | ASP.NET Core `10`, OpenAPI (`Microsoft.AspNetCore.OpenApi` `10.0.14`), Swagger UI (`Swashbuckle.AspNetCore.SwaggerUI` `10.3.1`, Development only) |
| **CQRS / Validation** | `MediatR` `12.5.0`, `FluentValidation.DependencyInjectionExtensions` `12.2.0` |
| **Data Access & Persistence** | SQL Server (`2025-latest` in Docker Compose; `2025-CU9-ubuntu-24.04` in CI), EF Core SQL Server `10.0.14` (9 `DbContext`s), `Microsoft.Data.SqlClient` `6.1.8`, `Dapper` `2.1.89` (Catalog) |
| **Identity & Security** | `Microsoft.AspNetCore.Identity.EntityFrameworkCore` `10.0.16`, `Microsoft.AspNetCore.Authentication.JwtBearer` `10.0.14`, `Microsoft.IdentityModel.JsonWebTokens` `8.19.2`, `System.Text.Json` `11.0.1` (security pin) |
| **Caching** | `Microsoft.Extensions.Caching.Hybrid` `10.11.1`, `Microsoft.Extensions.Caching.StackExchangeRedis` `10.0.16`, Redis `8-alpine` |
| **Search & Embeddings** | `Elastic.Clients.Elasticsearch` `8.17.4`, Elasticsearch & Kibana `8.17.4` (optional), Ollama `ollama/ollama:latest` (`bge-m3`, optional `semantic` profile), Google Gemini / OpenAI-compatible HTTP APIs |
| **Payments** | `Stripe.net` `53.2.0` (optional), built-in `Simulated` gateway (default) |
| **Logging & Diagnostics** | `Serilog.AspNetCore` `11.0.0`, `Serilog.Settings.Configuration` `11.0.0`, `Serilog.Sinks.Console` `6.1.1`, `Serilog.Sinks.MSSqlServer` `10.0.1`, `Serilog.Enrichers.Environment` `3.0.1`, `Serilog.Enrichers.Thread` `4.0.0`, `Microsoft.Extensions.Diagnostics.HealthChecks` `11.0.0` |
| **Testing & Coverage** | `xUnit` `2.9.3`, `xunit.runner.visualstudio` `3.1.4`, `Microsoft.NET.Test.Sdk` `17.13.0`, `Microsoft.AspNetCore.Mvc.Testing` `10.0.14`, `FluentAssertions` `8.11.0`, `Testcontainers.Redis` `4.17.0`, `coverlet.collector` `10.1.1` (Cobertura) |
| **Build & Tooling** | MSBuild (`Directory.Build.props`, deterministic builds, `packages.lock.json`), local `dotnet-ef` `10.0.14` ([`.config/dotnet-tools.json`](.config/dotnet-tools.json)) |
| **Containerization** | Docker multi-stage build ([`Dockerfile`](Dockerfile)), Docker Compose ([`docker-compose.yml`](docker-compose.yml)) |
| **CI/CD & Automation** | GitHub Actions (`ubuntu-24.04`, SHA-pinned actions), Dependabot, Gitleaks, Trivy, Anchore SBOM (CycloneDX), ReportGenerator, Roslyn Security SAST, CodeQL (`csharp`) |

---

## System Architecture

NorthStarRebuilt follows a **Modular Monolith** architecture organized around domain-aligned modules wired together in [`src/Host/NorthStarRebuilt/Startup/ModuleRegistrationExtensions.cs`](src/Host/NorthStarRebuilt/Startup/ModuleRegistrationExtensions.cs).

```mermaid
flowchart TB
    Client["API Clients / Swagger UI (Dev)"]

    subgraph Host["NorthStarRebuilt (ASP.NET Core 10 Host)"]
        Pipeline["Middleware Pipeline\nForwardedHeaders • CorrelationId • Serilog\nSecurityHeaders • ProblemDetails • CORS\nJWT Auth (Customer/Staff) • RateLimiting • Timeouts"]
        Health["Health Endpoints\n/health/live • /health/ready • /api/health"]
    end

    subgraph Modules["8 Domain Modules"]
        Admin["Admin\n(Audit, Reports, Dashboard, System)"]
        Auth["Auth\n(Customer & Staff JWT, TOTP MFA)"]
        Catalog["Catalog\n(Products, Categories, Brands, Reviews, Search)"]
        Cart["Cart"]
        Wishlist["Wishlist"]
        Inventory["Inventory\n(Stock, Reservations, Warehouses)"]
        Orders["Orders\n(Checkout, Order Lifecycle, Webhook)"]
        Payments["Payments\n(Simulated / Stripe, Webhooks)"]
    end

    subgraph Shared["Shared Cross-Cutting Libraries"]
        ApiCommon["NorthStar.Api.Common"]
        AppCommon["NorthStar.Application.Common\n(MediatR, FluentValidation)"]
        Caching["NorthStar.Infrastructure.Caching\n(HybridCache L1/L2)"]
    end

    subgraph Infra["Backing Services & External Integrations"]
        SQL["SQL Server\n(9 EF Core DbContexts)"]
        Redis["Redis 8\n(L2 Distributed Cache)"]
        ES["Elasticsearch 8.17.4\n(Optional Search Index)"]
        Embed["Embedding Provider\n(Optional: Gemini / OpenAI / Ollama)"]
        Stripe["Stripe API\n(Optional Payments)"]
    end

    Client --> Pipeline
    Pipeline --> Health
    Pipeline --> Modules
    Modules --> Shared
    Orders --> Payments
    Modules --> SQL
    Host --> SQL
    Caching --> Redis
    Catalog --> ES
    Catalog --> Embed
    Payments --> Stripe
```

### Module Breakdown

Each module lives as a set of projects grouped under solution folders in [`NorthStarRebuilt.slnx`](NorthStarRebuilt.slnx):

| Module | Layers | EF Core `DbContext` (Migration Order) | Key Responsibilities |
| :--- | :--- | :--- | :--- |
| **Logging** *(Host)* | Host (`NorthStarRebuilt/Logging`) | `01` `LoggingDbContext` | SQL Server application log storage, retention cleanup worker, sensitive-data masking. |
| **Auth** | `Api`, `Application`, `Infrastructure` | `02` `AuthDbContext` | ASP.NET Core Identity, customer & staff JWTs, refresh tokens, TOTP MFA, role/admin provisioning. |
| **Admin** | `Api`, `Application`, `Infrastructure` | `03` `AuditDbContext` | Audit trail & retention, dashboard summaries, customer lookups, reporting, system status. |
| **Catalog** | `Api`, `Application`, `Domain`*, `Infrastructure`, `Persistence` | `04` `CatalogDbContext` | Products, variants, images, brands, categories, reviews, soft-delete recovery, optional hybrid search. |
| **Cart** | `Api`, `Application`, `Domain`, `Infrastructure`, `Persistence` | `05` `CartDbContext` | Customer shopping cart operations and persistence. |
| **Wishlist** | `Api`, `Application`, `Domain`, `Infrastructure`, `Persistence` | `06` `WishlistDbContext` | Saved customer wishlist items with configurable item limit (`Wishlist:MaxItems`). |
| **Inventory** | `Api`, `Application`, `Domain`, `Infrastructure`, `Persistence` | `07` `InventoryDbContext` | Warehouses, stock levels, reservations, expiration sweep & outbox workers. |
| **Orders** | `Api`, `Application`, `Domain`, `Infrastructure`, `Persistence` | `08` `OrdersDbContext` | Checkout orchestration, order lifecycle, idempotency leases, outbox worker, payment webhook handler. |
| **Payments** | `Api`, `Application`, `Domain`, `Infrastructure`, `Persistence` | `09` `PaymentsDbContext` | Payment intents/sessions (`Simulated` or `Stripe`), admin payment operations, Stripe webhook verification. |

*\*Note: The Catalog domain folder is named `NorthStar.Domain.Products/` containing `NorthStar.Domain.Catalog.csproj`.*

When `Payments:Provider` is set to `Stripe`, `ModuleRegistrationExtensions` registers `PaymentsModuleOrderGatewayAdapter` as the Orders module `IPaymentGateway` before calling `AddOrdersInfrastructure` (which otherwise falls back to `SimulatedPaymentGateway`).

### API Surface Overview

| Module | Base Routes |
| :--- | :--- |
| **Admin** | `/api/admin/audit`, `/api/admin/customers`, `/api/admin/dashboard`, `/api/admin/reports`, `/api/admin/system` |
| **Auth** | `/api/auth`, `/api/admin/auth`, `/api/admin/staff` |
| **Catalog** | `/api/catalog`, `/api/catalog/products`, `/api/catalog/admin`, `/api/catalog/admin/categories`, `/api/catalog/admin/products`, `/api/catalog/admin/products/deleted`, `/api/catalog/admin/products/{productId}/images`, `/api/catalog/admin/products/{productId}/variants` |
| **Cart** | `/api/cart` |
| **Wishlist** | `/api/wishlist` |
| **Inventory** | `/api/inventory`, `/api/inventory/reservations`, `/api/warehouses` |
| **Orders** | `/api/checkout`, `/api/orders`, `/api/admin/orders`, `/api/orders/payments/webhook` |
| **Payments** | `/api/payments`, `/api/admin/payments`, `/api/payments/webhooks/stripe` |
| **Health** | `/health/live`, `/health/ready`, `/api/health` |

Detailed module-specific guides exist in [`docs/payments-stripe-integration.md`](docs/payments-stripe-integration.md), [`docs/ELASTICSEARCH_DEEP_DIVE.md`](docs/ELASTICSEARCH_DEEP_DIVE.md), [`NorthStar_Elasticsearch_Semantic_Search_Architecture.md`](NorthStar_Elasticsearch_Semantic_Search_Architecture.md), [`NorthStar_SQLServer_Elasticsearch_Data_Consistency_Architecture_Audit.md`](NorthStar_SQLServer_Elasticsearch_Data_Consistency_Architecture_Audit.md), and module `README.md` files (e.g., [`src/Catalog/NorthStar.Api.Catalog/README.md`](src/Catalog/NorthStar.Api.Catalog/README.md), [`src/Auth/NorthStar.Infrastructure.Auth/README.md`](src/Auth/NorthStar.Infrastructure.Auth/README.md)).

### Request & Middleware Pipeline

Configured in [`src/Host/NorthStarRebuilt/Startup/MiddlewarePipelineExtensions.cs`](src/Host/NorthStarRebuilt/Startup/MiddlewarePipelineExtensions.cs):

1. `UseForwardedHeaders` (reverse proxy support)
2. `CorrelationIdMiddleware`
3. `UseSerilogRequestLogging`
4. `SecurityHeadersMiddleware`
5. `UseExceptionHandler` & `UseStatusCodePages` (RFC `application/problem+json` error responses)
6. `UseHsts` & `UseHttpsRedirection` (non-Development environments, configurable)
7. OpenAPI (`/openapi/v1.json`) & Swagger UI (`/swagger`, **Development only**, mapped before routing/auth/rate-limiting)
8. `UseRouting` → `UseCors(AuthPolicies.SpaClient)` → `UseAuthentication` → `UserContextLoggingMiddleware` → `UseAuthorization` → `UseRateLimiter` → `UseRequestTimeouts` → `UseResponseCachingWithObservability`
9. Endpoint mapping: `/`, health checks, and module controllers.

---

## Repository Structure

```text
NorthStarRebuilt/
├── .config/
│   └── dotnet-tools.json              # Local tool manifest (dotnet-ef 10.0.14)
├── .github/
│   ├── CODEOWNERS                     # Repository review ownership rules
│   ├── dependabot.yml                 # Weekly NuGet, GitHub Actions, and Docker updates
│   └── workflows/
│       ├── ci.yml                     # Mandatory PR/push CI pipeline + CI Gate
│       ├── security.yml               # Trivy IaC/FS, Roslyn SAST, CodeQL (C#)
│       └── live-integration.yml       # Manual/weekly Stripe & Gemini live checks
├── docker/
│   └── sqlserver/
│       ├── init-catalog.sql           # Docker SQL Server DB & app login initialization
│       └── backups/                   # Mounted backup directory (.gitkeep + local backup)
├── docs/
│   ├── ci-pipeline.md                 # Detailed CI architecture & test manifest
│   ├── ELASTICSEARCH_DEEP_DIVE.md     # Elasticsearch design & operations guide
│   └── payments-stripe-integration.md # Stripe Checkout & webhook integration guide
├── scripts/
│   ├── ci/
│   │   ├── run-tests.sh               # Non-overlapping test runner (TRX + Cobertura)
│   │   ├── summarize-sarif.py         # Roslyn SAST SARIF gate & summary generator
│   │   ├── summarize-trx.py           # TRX summary & silent-skip guard
│   │   ├── validate-ef-migrations.sh  # 9-DbContext drift check, apply & SQL scripts
│   │   └── verify-local.ps1           # Local Windows mirror of CI checks
│   ├── Migrate-LocalDbToDocker.ps1    # Helper to move LocalDB data to Docker SQL Server
│   ├── Seed-ClothingCatalog.ps1       # Idempotent HTTP catalog seeding script (100 products)
│   └── README.md                      # Catalog seeding & LocalDB setup documentation
├── NorthStarRebuilt/                  # Composition root / ASP.NET Core 10 host
│   ├── Authentication/                # Customer/Staff JWT & fresh-MFA handlers
│   ├── HealthChecks/                  # /health/live, /health/ready, /api/health
│   ├── Http/                          # Exception handler & OpenAPI transformers
│   ├── Logging/                       # Serilog setup, LoggingDbContext, redaction, retention
│   ├── Security/                      # Kestrel, CORS, headers, rate limits, startup checks
│   └── Startup/                       # Program helpers, HostCommand CLI, module wiring
├── NorthStar.Api.*                    # 8 module API layers + NorthStar.Api.Common
├── NorthStar.Application.*            # 8 module Application layers + NorthStar.Application.Common
├── NorthStar.Domain.*                 # 6 module Domain layers (Catalog uses Domain.Products/)
├── NorthStar.Infrastructure.*         # 8 module Infrastructure layers + Caching
├── NorthStar.Persistence.*            # 6 module Persistence layers (EF Core + Dapper in Catalog)
├── NorthStar.*.Tests                  # 25 xUnit test projects (Domain, App, Infra, API, Integration, Security)
├── Directory.Build.props              # Deterministic builds, NuGetAudit, locked restores, coverlet
├── Dockerfile                         # Hardened multi-stage non-root runtime image
├── docker-compose.yml                 # Local stack: SQL Server, Redis, ES, Kibana, API, Ollama
├── docker-entrypoint.sh               # Dev auto-migrations + API launcher
├── global.json                        # Pinned .NET 10.0.405 SDK
├── NuGet.config                       # Package source mapping (nuget.org only)
├── coverlet.runsettings               # Cobertura coverage exclusions
├── .env.example                       # Template environment variables (safe placeholders)
├── LICENSE                            # MIT License
├── SECURITY.md                        # Vulnerability reporting policy & controls
└── NorthStarRebuilt.slnx              # XML solution file (65 projects)
```

> **Note:** A directory `NorthWind.Application.Catalog/` exists on disk containing only `obj/` build artifacts; it is not part of `NorthStarRebuilt.slnx`.

---

## Prerequisites

- **Git**
- **.NET SDK `10.0.405`** (or compatible `10.0.x` feature band as configured in [`global.json`](global.json); prereleases disallowed)
- **Docker Engine / Docker Desktop** with Compose v2 — required for the containerized stack, Testcontainers (`redis:8-alpine`), or disposable SQL Server
- **SQL Server** — either containerized via `docker-compose.yml` (`mcr.microsoft.com/mssql/server:2025-latest`), or Windows LocalDB (`(localdb)\TestDB`) for local non-containerized development
- **Python 3** *(optional locally, used in CI)* — required only if running `scripts/ci/summarize-trx.py` or `scripts/ci/summarize-sarif.py`
- **Bash** *(optional on Windows)* — required only if running `scripts/ci/*.sh` directly (Windows users can run `scripts/ci/verify-local.ps1` instead)

---

## Installation and Setup

### 1. Clone the Repository

```bash
git clone https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt.git
cd NorthStarRebuilt
```

### 2. Verify SDK & Restore Locked Dependencies

```bash
dotnet --version
dotnet restore NorthStarRebuilt.slnx --locked-mode
dotnet tool restore
```

### Option A: Full Containerized Stack (Docker Compose)

1. Copy the environment template and replace every placeholder with strong local secrets (never commit `.env`):

   ```bash
   cp .env.example .env
   ```

   > Avoid `$`, `;`, `=`, and quotes inside SQL passwords so Docker Compose interpolation and ADO.NET connection strings parse cleanly.

2. Build and start the full stack (SQL Server + init, Redis, Elasticsearch + init, Kibana, and API):

   ```bash
   docker compose up -d --build
   ```

   To include the optional local Ollama embedding service (`bge-m3`):

   ```bash
   docker compose --profile semantic up -d
   docker exec northstar-ollama ollama pull bge-m3
   ```

3. On startup in `Development`, [`docker-entrypoint.sh`](docker-entrypoint.sh) automatically runs migrations for all 9 modules (`logging`, `auth`, `audit`, `catalog`, `cart`, `wishlist`, `inventory`, `orders`, `payments`) and launches the API on `http://127.0.0.1:8080`.

### Option B: Local .NET Host + Backing Services

1. Start only the infrastructure containers you need:

   ```bash
   docker compose up -d sqlserver sqlserver-init redis elasticsearch kibana
   # Or Redis only (when using SQL Server LocalDB):
   docker compose up -d redis
   ```

2. Configure required secrets (`ConnectionStrings:Catalog` if not using `appsettings.Development.json`, and `Jwt:SecretKey` — a Base64-encoded key of at least 32 bytes) using .NET User Secrets (`UserSecretsId`: `NorthStarRebuilt-Catalog-Development`) or environment variables:

   ```bash
   dotnet user-secrets set "Jwt:SecretKey" "<BASE64_32_BYTE_KEY>" --project NorthStarRebuilt
   ```

3. Initialize all 9 module databases in order (Development environment only):

   ```bash
   for module in logging auth audit catalog cart wishlist inventory orders payments; do
     dotnet run --project NorthStarRebuilt -- "--initialize-${module}"
   done
   ```

4. *(Optional)* Seed the clothing catalog (100 products, 600 variants, 300 reviews) over HTTP — see [`scripts/README.md`](scripts/README.md) for prerequisite admin provisioning and `NORTHSTAR_CATALOG_ADMIN_TOKEN`:

   ```powershell
   ./scripts/Seed-ClothingCatalog.ps1
   ```

---

## Configuration and Environment Variables

Configuration is layered through `NorthStarRebuilt/appsettings.json`, `NorthStarRebuilt/appsettings.Development.json`, .NET User Secrets, and environment variables (double underscore `__` separates nested sections).

### Docker Compose (`.env` from [`.env.example`](.env.example))

| Variable | Required | Default / Placeholder | Purpose |
| :--- | :---: | :--- | :--- |
| `ELASTIC_VERSION` | No | `8.17.4` | Elasticsearch & Kibana container image tag |
| `ELASTIC_PASSWORD` | Yes | `CHANGE_ME_STRONG_ELASTIC_PASSWORD` | Password for Elasticsearch `elastic` user |
| `KIBANA_SYSTEM_PASSWORD` | Yes | `CHANGE_ME_STRONG_KIBANA_PASSWORD` | Password for `kibana_system` user |
| `KIBANA_ENCRYPTION_KEY` | Yes | 32+ char placeholder | Kibana encrypted saved objects key |
| `KIBANA_REPORTING_KEY` | Yes | 32+ char placeholder | Kibana reporting encryption key |
| `KIBANA_SECURITY_KEY` | Yes | 32+ char placeholder | Kibana security encryption key |
| `MSSQL_IMAGE_TAG` | No | `2025-latest` | SQL Server container image tag |
| `MSSQL_HOST_PORT` | No | `14330` | Loopback host port mapped to container `1433` |
| `MSSQL_DB_NAME` | No | `Catalog` | Initial database name created by `sqlserver-init` |
| `MSSQL_SA_PASSWORD` | Yes | `CHANGE_ME_STRONG_SA_PASSWORD_123!` | SQL Server `sa` password |
| `MSSQL_APP_USER` | Yes | `northstar_app` | Application SQL login created by `sqlserver-init` |
| `MSSQL_APP_PASSWORD` | Yes | `CHANGE_ME_STRONG_APP_PASSWORD_123!` | Password for application SQL login |
| `JWT_SECRET_KEY` | Yes | Base64 32-byte minimum | Signing key passed as `Jwt__SecretKey` to the API container |
| `PAYMENTS_PROVIDER` | No | `Simulated` | Set to `Stripe` to enable Stripe Checkout integration |
| `PAYMENTS_STRIPE_API_KEY` | Conditional | *(empty)* | Stripe secret/restricted key when `PAYMENTS_PROVIDER=Stripe` |
| `PAYMENTS_STRIPE_WEBHOOK_SECRET` | Conditional | *(empty)* | Stripe webhook signing secret |
| `ORDERS_PAYMENT_WEBHOOK_SECRET` | No | *(empty)* | Secret for `/api/orders/payments/webhook` |
| `SEMANTIC_SEARCH_ENABLED` | No | `false` | Enables hybrid lexical + vector search |
| `SEMANTIC_SEARCH_PROVIDER` | No | `Google` | `Google`, `OpenAiCompatible`, or `Ollama` |
| `SEMANTIC_SEARCH_BASE_URL` | No | `https://generativelanguage.googleapis.com/v1beta` | Embedding endpoint base URL |
| `SEMANTIC_SEARCH_MODEL` | No | `gemini-embedding-2` | Embedding model identifier |
| `SEMANTIC_SEARCH_DIMENSIONS` | No | `768` | Vector embedding dimension count |
| `SEMANTIC_SEARCH_API_KEY` | Conditional | *(empty)* | Provider API key (not required for local Ollama) |

### Key Application Settings (`NorthStarRebuilt/appsettings.json`)

| Section | Notable Defaults |
| :--- | :--- |
| `DatabaseLogging` / `LogRetention` | SQL Server sink enabled (`dbo.ApplicationLogs`), 30-day retention, hourly cleanup worker |
| `Audit` | 365-day retention, hourly cleanup worker enabled |
| `Caching` | Enabled; HybridCache L2 Redis enabled (`InstanceName: "northstar:"`), 10m distributed / 30s local defaults |
| `Elasticsearch` | Disabled by default (`http://127.0.0.1:9200`, alias `northstar-products`) |
| `SemanticSearch` | Disabled by default; `int8_hnsw`, RRF `K=60`, `LexicalWeight=1.0`, `SemanticWeight=0.85`, background embedding worker enabled |
| `Security` | `Headers`, `ReverseProxy`, `Cors` (empty origins by default), `RequestLimits` (1 MB body max, 20s default timeout), `RateLimiting`, `Https` (HSTS + redirection in non-Dev) |
| `Jwt` / `StaffJwt` | Customer issuer `NorthStar.Api`, audience `NorthStar.Client` (15m); Staff audience `NorthStar.Admin` (10m, `RequireMfa: true`, 5m fresh MFA window) |
| `Inventory` / `Orders` / `Payments` | Outbox workers enabled (10s poll, 5 max retries); `Payments:Provider = "Simulated"` |

---

## Running the Application

### Local Development

```bash
# HTTP profile (http://localhost:5212, Swagger at http://localhost:5212/swagger)
dotnet run --project NorthStarRebuilt --launch-profile http

# HTTPS profile (https://localhost:7137 and http://localhost:5212)
dotnet run --project NorthStarRebuilt --launch-profile https
```

### Build & Production Container

```bash
# Deterministic Release build
dotnet build NorthStarRebuilt.slnx -c Release --no-restore

# Build hardened non-root container image
docker build -t northstar-api:local .
```

The container listens on port `8080` (`ASPNETCORE_HTTP_PORTS=8080`), runs as non-root `USER $APP_UID`, disables .NET diagnostics (`DOTNET_EnableDiagnostics=0`), and exposes a built-in `HEALTHCHECK` against `/health/live`.

### Host CLI Commands (Migrations, Provisioning, Reindexing)

Implemented in [`src/Host/NorthStarRebuilt/Startup/HostCommand.cs`](src/Host/NorthStarRebuilt/Startup/HostCommand.cs). Run **one command at a time**:

| Command Flag | Environment | Purpose & Required Env Vars |
| :--- | :--- | :--- |
| `--initialize-logging` | Development only | Applies `LoggingDbContext` migrations |
| `--initialize-auth` | Development only | Applies `AuthDbContext` migrations |
| `--initialize-audit` | Development only | Applies `AuditDbContext` migrations |
| `--initialize-catalog` | Development only | Applies `CatalogDbContext` migrations (no sample rows) |
| `--initialize-cart` | Development only | Applies `CartDbContext` migrations |
| `--initialize-wishlist` | Development only | Applies `WishlistDbContext` migrations |
| `--initialize-inventory` | Development only | Applies `InventoryDbContext` migrations |
| `--initialize-orders` | Development only | Applies `OrdersDbContext` migrations |
| `--initialize-payments` | Development only | Applies `PaymentsDbContext` migrations |
| `--provision-auth-roles` | Any | Creates baseline Auth roles |
| `--provision-auth-admin` | Any | Creates customer/admin account (`NORTHSTAR_AUTH_ADMIN_EMAIL`, `NORTHSTAR_AUTH_ADMIN_PASSWORD`) |
| `--provision-staff-admin` | Any | Creates Staff `SuperAdmin` (`NORTHSTAR_STAFF_ADMIN_EMAIL`, `NORTHSTAR_STAFF_ADMIN_PASSWORD`, optional `NORTHSTAR_STAFF_ADMIN_NAME`, `NORTHSTAR_STAFF_ADMIN_TOTP_SECRET`) |
| `--reindex-products` | Any (`Elasticsearch:Enabled=true`) | Runs full Elasticsearch product reindex & alias swap |

### Health Check Endpoints

| Endpoint | Purpose | Rate Limited |
| :--- | :--- | :---: |
| `/health/live` | Liveness probe (no dependency checks) | Yes (`HealthProbeRateLimit`) |
| `/health/ready` | Readiness probe (runs cached `database` check) | Yes (`HealthProbeRateLimit`) |
| `/api/health` | Detailed JSON readiness status (`200` Healthy/Degraded, `503` Unhealthy) | Yes (`HealthProbeRateLimit`) |

---

## Testing Strategy

All **25 test projects** are partitioned into non-overlapping suites managed by [`scripts/ci/run-tests.sh`](scripts/ci/run-tests.sh) (Linux/macOS/CI) and [`scripts/ci/verify-local.ps1`](scripts/ci/verify-local.ps1) (Windows PowerShell). Code coverage is collected via `coverlet.collector` in Cobertura format using [`coverlet.runsettings`](coverlet.runsettings) (excluding test assemblies, `Migrations/`, and `obj/`).

| Suite | Scope | External Dependencies | Minimum Executed Guard (CI) |
| :--- | :--- | :--- | :---: |
| `fast` | 6 Domain + 7 Application unit test projects + non-live/non-migration `NorthStar.Infrastructure.Catalog.Tests` | None | `200` |
| `security` | `NorthStar.Security.Tests` (JWT/RBAC, MFA, CORS, rate limits, headers, webhooks, log redaction) | None | `20` |
| `integration` | 11 projects covering Admin, Catalog API, Auth Infra, Caching (Testcontainers Redis), Catalog Migrations, Cart/Inventory/Orders/Payments/Wishlist Integration, and Catalog Persistence | SQL Server (`NORTHSTAR_TEST_SQLSERVER`) + Docker (Redis) | `150` |
| `live-stripe` | `NorthStar.Integration.Payments.Tests` (`Category=LiveIntegration`) | `NORTHSTAR_STRIPE_TEST_API_KEY` (`rk_test_*` or `sk_test_*`) | `1` |
| `live-gemini` | Google Gemini embedding connectivity test | `NORTHSTAR_RUN_LIVE_GEMINI_TESTS=true`, `SemanticSearch__ApiKey` | `1` |

### Executing Tests

```powershell
# Windows local CI mirror (build + fast + security)
./scripts/ci/verify-local.ps1
./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
./scripts/ci/verify-local.ps1 -IncludeIntegration
```

```bash
# Linux/macOS/Git Bash via CI runner (after dotnet build -c Release)
bash scripts/ci/run-tests.sh fast TestResults/fast
bash scripts/ci/run-tests.sh security TestResults/security

# Integration tests (requires reachable SQL Server & Docker)
export NORTHSTAR_TEST_SQLSERVER="Server=127.0.0.1,14330;Database=master;User Id=sa;Password=<SA_PASSWORD>;Encrypt=True;TrustServerCertificate=True;Connect Timeout=60"
bash scripts/ci/run-tests.sh integration TestResults/integration
```

---

## CI/CD Pipeline

NorthStarRebuilt runs four GitHub Actions workflows (`ci.yml`, `security.yml`, `release.yml`, and `live-integration.yml`) on pinned `ubuntu-24.04` runners with least-privilege `permissions: contents: read` and third-party actions pinned to full 40-character commit SHAs. Detailed guides are maintained in [`docs/ci-pipeline.md`](docs/ci-pipeline.md), [`docs/release-engineering.md`](docs/release-engineering.md), [`docs/container-packaging.md`](docs/container-packaging.md), [`docs/container-registry.md`](docs/container-registry.md), [`docs/supply-chain-security.md`](docs/supply-chain-security.md), [`docs/database-migration-release.md`](docs/database-migration-release.md), and [`docs/pre-cd-readiness.md`](docs/pre-cd-readiness.md).

```mermaid
flowchart TD
    Trigger["push(master) | pull_request(master) | merge_group | workflow_dispatch"]
    Trigger --> Build["build\n(Restore --locked-mode, NuGetAudit, Release Build)"]
    Trigger --> Secrets["secrets-scan\n(Gitleaks full history)"]

    Build --> Fast["fast-tests\n(13 Unit + Catalog Search/Eval)"]
    Build --> Security["security-tests\n(NorthStar.Security.Tests)"]
    Build --> Integration["integration-tests\n(SQL Server + Testcontainers Redis)"]
    Build --> EfMig["ef-migrations\n(9 DbContexts Drift Check + Apply + SQL Scripts)"]
    Build --> Docker["docker\n(Buildx + Non-root /health/live Smoke + Trivy + SBOM)"]

    Fast --> Coverage["coverage-report\n(ReportGenerator: Cobertura + HTML + Summary)"]
    Security --> Coverage
    Integration --> Coverage

    Build --> Gate["CI Gate (Single Required Branch Check)"]
    Secrets --> Gate
    Fast --> Gate
    Security --> Gate
    Integration --> Gate
    EfMig --> Gate
    Docker --> Gate
```

| Workflow | File | Triggers | Key Outputs / Artifacts |
| :--- | :--- | :--- | :--- |
| **CI** | [`.github/workflows/ci.yml`](.github/workflows/ci.yml) | `push`/`pull_request`/`merge_group` on `master`, `workflow_dispatch` | TRX + Cobertura test results (14d), aggregated coverage report (30d), idempotent EF SQL migration scripts + SHA-256 checksums (30d), CycloneDX SBOM (30d) |
| **Security Analysis** | [`.github/workflows/security.yml`](.github/workflows/security.yml) | `push`/`pull_request` on `master`, weekly Monday `04:00 UTC`, `workflow_dispatch` | Trivy IaC & filesystem scan (`HIGH,CRITICAL`), Roslyn SAST (`AnalysisModeSecurity=All`, SARIF 2.1, 30d), CodeQL (`csharp`, active when repo is public or `vars.ENABLE_CODEQL == 'true'`) |
| **Live External Integration** | [`.github/workflows/live-integration.yml`](.github/workflows/live-integration.yml) | `workflow_dispatch` (inputs), weekly Monday `03:00 UTC` (Stripe Test Mode) | Live Stripe Test Mode & optional Gemini connectivity TRX results (14d) |

> **Deployment Note:** No automated production deployment workflow is currently implemented in `.github/workflows/`. The CI pipeline validates build, tests, migrations, container runtime smoke checks, and generates deployment-ready EF SQL script artifacts and SBOMs.

---

## Security

See [`SECURITY.md`](SECURITY.md) for the complete policy and private vulnerability reporting instructions.

- **Vulnerability Reporting:** Do **not** open public GitHub issues for security flaws. Use **GitHub Private Vulnerability Reporting** (`Security` → `Advisories` → `Report a vulnerability`). Acknowledgment within 3 business days; triage plan within 7 business days for verified High/Critical issues.
- **Supply Chain Integrity:** Locked NuGet restores (`--locked-mode` with `packages.lock.json`), single-source package mapping in [`NuGet.config`](NuGet.config), `NuGetAudit` (`NuGetAuditMode=all`, `NuGetAuditLevel=moderate`) failing builds on `NU1903`/`NU1904`, explicit security pin on `System.Text.Json` `11.0.1`, and weekly Dependabot PRs ([`.github/dependabot.yml`](.github/dependabot.yml)).
- **Static & Container Analysis:** Roslyn `.NET 10` security analyzers (`AnalysisModeSecurity=All`), CodeQL (`csharp`, conditional on visibility/`ENABLE_CODEQL`), full-history Gitleaks secret scanning, Trivy container/IaC/filesystem scanning (`HIGH,CRITICAL` exit code 1), and CycloneDX SBOM generation.
- **Application & Runtime Controls:** Non-root container user (`USER $APP_UID`), loopback-only port bindings in `docker-compose.yml`, Kestrel server header disabled, body size and request timeout limits, security headers (`Content-Security-Policy`, `Referrer-Policy`, `Permissions-Policy`, HSTS in non-Dev), dual-audience JWT with TOTP MFA and fresh-MFA enforcement, rate limiting, and sensitive-data log redaction — continuously verified by `NorthStar.Security.Tests`.
- **Secrets Hygiene:** Real credentials must never be committed; `.env` is excluded from Git and templated in [`.env.example`](.env.example).

---

## Development Workflow

- **Branching:** Default branch is `master`. Feature and fix changes are merged via pull requests gated by the single `CI Gate` check.
- **Commit Convention:** Recent repository history follows **Conventional Commits** (e.g., `feat(catalog): ...`, `fix(security): ...`, `chore(docker): ...`, `ci: ...`, `perf(tests): ...`).
- **Code Review & Ownership:** [`.github/CODEOWNERS`](.github/CODEOWNERS) assigns `@mahmoud-abdalmaksoud` for CI/CD workflows, build/supply-chain config, container files, security-critical modules (Auth, Admin, Payments, Security), and all `**/Migrations/` folders.
- **EF Core Migrations:** After modifying any entity model, add a migration to the corresponding project and verify zero drift across all 9 `DbContext`s:

  ```bash
  bash scripts/ci/validate-ef-migrations.sh check
  ```

  or on Windows:

  ```powershell
  ./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
  ```

- **Updating NuGet Packages:** Run `dotnet restore NorthStarRebuilt.slnx --force-evaluate` after intentional package changes and commit the updated `packages.lock.json` files.
- **Code Style:** Enforced via [`.editorconfig`](.editorconfig) and [`.gitattributes`](.gitattributes), with `AnalysisLevel=latest-recommended` in [`Directory.Build.props`](Directory.Build.props).

---

## Troubleshooting

- **`--locked-mode` restore fails after package edits:** Regenerate lockfiles with `dotnet restore NorthStarRebuilt.slnx --force-evaluate` and commit the modified `packages.lock.json` files.
- **SDK version mismatch:** Check `dotnet --version` against [`global.json`](global.json) (`10.0.405`, `latestFeature` roll-forward). Prerelease SDKs are disallowed.
- **Docker Compose fails with missing env vars or SQL connection errors:** Ensure `.env` exists (copied from `.env.example`) with all required variables set. Avoid `$`, `;`, `=`, and quotes inside SQL passwords.
- **SQL Server port conflicts on Windows:** `docker-compose.yml` binds SQL Server to `127.0.0.1:14330` by default to avoid clashing with local SQL Server on `1433`. Adjust `MSSQL_HOST_PORT` in `.env` if needed.
- **Integration tests fail with missing SQL Server connection string:** Set `NORTHSTAR_TEST_SQLSERVER` and ensure Docker is running (required for `Testcontainers.Redis`).
- **`--initialize-*` throws `"only available in Development"`:** Host migration flags refuse to run outside `ASPNETCORE_ENVIRONMENT=Development`. Use idempotent SQL scripts from `scripts/ci/validate-ef-migrations.sh` for non-Development environments.
- **`--reindex-products` throws `"Elasticsearch product search is disabled"`:** Set `Elasticsearch:Enabled=true` and verify Elasticsearch connectivity before running the command.

---

## Roadmap

A formal product or architectural roadmap has not yet been documented in this repository. Current capabilities and design audits are tracked in the `docs/` directory and root architecture markdown documents.

---

## Contributing

Please read [`CONTRIBUTING.md`](CONTRIBUTING.md) for full details on local setup, coding conventions, EF Core migrations, dependency lockfiles, testing, and pull request requirements.

Quick summary:

1. Create a branch from `master`.
2. Make minimal, well-scoped changes adhering to [`.editorconfig`](.editorconfig) and module boundary conventions.
3. Update `packages.lock.json` if dependencies change, and include EF Core migrations if any `DbContext` model changes.
4. Run local verification before opening a pull request:
   - Windows: `./scripts/ci/verify-local.ps1` (add `-IncludeEfDriftCheck` / `-IncludeIntegration` as applicable).
   - Linux/macOS: `bash scripts/ci/run-tests.sh fast` and `bash scripts/ci/run-tests.sh security`.
5. Open a pull request targeting `master` using Conventional Commit style and ensure the `CI Gate` check passes.
6. For security vulnerabilities, follow [`SECURITY.md`](SECURITY.md) instead of opening a public issue or PR.

---

## License

This project is licensed under the **MIT License**. See [`LICENSE`](LICENSE) for full terms.

Copyright (c) 2026 Mahmoud Ahmed (`mahmoud-abdalmaksoud`).

---

## Maintainers and Acknowledgments

- **Repository Owner / Maintainer:** Mahmoud Ahmed ([`@mahmoud-abdalmaksoud`](https://github.com/mahmoud-abdalmaksoud)) — verified via [`LICENSE`](LICENSE) and [`.github/CODEOWNERS`](.github/CODEOWNERS).
- **Demo Catalog Media Sources:** Referenced in [`scripts/README.md`](scripts/README.md) — [Fake Store API image repository](https://github.com/keikaavousi/fake-store-api/tree/master/public/img) and [DummyJSON clothing products](https://dummyjson.com/products).
