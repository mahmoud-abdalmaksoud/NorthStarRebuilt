# Pre-CD Readiness & Continuous Delivery Handoff Specification

## 1. Purpose & Boundary

This document defines the verified **Pre-CD Readiness** state of `NorthStarRebuilt` and serves as the technical handoff contract for a future Continuous Delivery (CD) pipeline.

**Strict Scope Boundary**: This repository implements CI, Security, Release Versioning, Container Packaging, GHCR Publishing, Supply-Chain Attestations, Migration Packaging, and Release Manifest generation. It intentionally does **not** implement automated environment deployments, infrastructure provisioning, or production database execution.

## 2. Workflow Architecture Summary

| Workflow | File | Triggers | Purpose |
| :--- | :--- | :--- | :--- |
| **CI** | `.github/workflows/ci.yml` | `push(master)`, `pull_request(master)`, `merge_group`, `workflow_dispatch` | Locked restore, NuGetAudit, Release build, changed-file `dotnet format`, Gitleaks, Fast/Security/Integration tests, Coverage Gate (`>=75%` line, `>=55%` branch, `>=70%` changed-code), 9 EF migrations, Docker smoke + Trivy + SBOM, unified `CI Gate` |
| **Security Analysis** | `.github/workflows/security.yml` | `push(master)`, `pull_request(master)`, weekly Mon `04:00 UTC`, `workflow_dispatch` | Trivy IaC/FS scan, Roslyn `.NET 10` Security SAST (`AnalysisModeSecurity=All`), CodeQL C# SAST, unified `Security Gate` |
| **Release & Container Publish** | `.github/workflows/release.yml` | `push` tags `v*.*.*`, `workflow_dispatch` (dry-run or publish) | SemVer & `Directory.Build.props` validation, `master` ancestry check, tests + SAST, 9 versioned EF SQL artifacts, Docker verify-before-push, GHCR publish + digest capture, SLSA + SBOM attestations, `release-manifest.json`, GitHub Release |
| **Live External Integration** | `.github/workflows/live-integration.yml` | `workflow_dispatch`, weekly Mon `03:00 UTC` | Opt-in Stripe Test Mode & Google Gemini connectivity checks (`live-integration` environment) |

## 3. Pre-Release Verification Procedure

Run locally on Windows before tagging a release:
```powershell
./scripts/release/verify-pre-cd.ps1 -Version "1.0.0" -IncludeMigrations -IncludeDocker -RequireCleanGit
```

Run a non-publishing dry run on GitHub Actions:
```bash
gh workflow run release.yml --ref master -f release_tag=v1.0.0 -f publish_to_ghcr=false
```

## 4. CD Handoff Specification

A future CD workflow (`.github/workflows/cd.yml`) must consume **only** the immutable release artifacts produced by `.github/workflows/release.yml`:

### 4.1 Container Artifact
- **Registry**: `ghcr.io`
- **Repository**: `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt`
- **Canonical Identity**: `image.immutableRef` (`ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest>`) from `release-manifest.json`
- **Pre-Deploy Verification**:
  ```bash
  gh attestation verify oci://ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest> --owner mahmoud-abdalmaksoud
  ```

### 4.2 Database Migration Artifacts
- **Artifact**: `ef-migrations-<version>.tar.gz` attached to the GitHub Release for `v<version>`.
- **Integrity Check**: Verify `sha256sum -c release-checksums.sha256` and `sha256sum -c checksums.sha256`.
- **Execution Order**: Execute `01-Logging-LoggingDbContext.sql` through `09-Payments-PaymentsDbContext.sql` sequentially using a dedicated migration identity before starting new API containers.

### 4.3 Required Runtime Configuration (Non-Secret)
- `ASPNETCORE_ENVIRONMENT=Production` (or `Staging`)
- `ASPNETCORE_HTTP_PORTS=8080`
- `AllowedHosts=<explicit-production-hostnames>` (wildcard `*` fails `ValidateProductionSecurityStartup`)
- `Security__StrictProductionChecks=true`
- `Security__Cors__AllowedOrigins__0=https://<frontend-origin>`
- `Security__ReverseProxy__KnownProxies__0=<proxy-ip>` (or `KnownNetworks__0=<cidr>`)
- `Payments__Provider=Stripe`
- `Payments__Stripe__SuccessUrl=https://<frontend-origin>/checkout/success?session_id={CHECKOUT_SESSION_ID}&order_id={ORDER_ID}`
- `Payments__Stripe__CancelUrl=https://<frontend-origin>/checkout/cancel?order_id={ORDER_ID}`
- `Caching__Enabled=true`, `Caching__Redis__Enabled=true`, `Caching__Redis__InstanceName=northstar:`
- `Elasticsearch__Enabled=true`, `Elasticsearch__Url=<es-url>` (if search indexing is enabled)

### 4.4 Required Secrets (By Name Only — Never Hardcoded)
- `ConnectionStrings__Catalog` (SQL Server connection string with `Encrypt=True;TrustServerCertificate=False` and least-privilege DML-only runtime login)
- `ConnectionStrings__Redis` (TLS-enabled Redis endpoint + password)
- `Jwt__SecretKey` (>= 32-byte cryptographically random secret)
- `Payments__Stripe__ApiKey`
- `Payments__Stripe__WebhookSecret`
- `Orders__Payment__WebhookSecret`
- `Elasticsearch__Password` (when `Elasticsearch__Enabled=true`)
- `SemanticSearch__ApiKey` (when `SemanticSearch__Enabled=true`)
- `Authentication__Google__ClientId` / `Authentication__Google__ClientSecret` (when Google OAuth is enabled)

### 4.5 Health Probes, Ports & Operational Constraints
- **Exposed Container Port**: `8080/tcp` (HTTP behind TLS-terminating reverse proxy / load balancer).
- **Liveness Probe**: `GET /health/live` (HTTP `200`).
- **Readiness Probe**: `GET /health/ready` (HTTP `200` healthy/degraded-cache; HTTP `503` if SQL Server unreachable).
- **Diagnostics Endpoint**: `GET /api/health` (JSON check breakdown; never exposes secrets).
- **Runtime User**: Non-root `UID 1654` (`$APP_UID`), read-only `/app`, `DOTNET_EnableDiagnostics=0`.
- **Runtime Dependencies**: SQL Server 2025 (required), Redis 8 (optional; graceful L1/DB fallback + `Degraded` health), Elasticsearch 8 (optional), Stripe API (required when `Payments__Provider=Stripe`).
- **Expected Startup Behavior**: Binds `http://0.0.0.0:8080`, runs `ValidateProductionSecurityStartup` (fail-fast when `Security__StrictProductionChecks=true`), does **not** run EF migrations, responds `200` on `/health/live` within ~2-5 seconds.
