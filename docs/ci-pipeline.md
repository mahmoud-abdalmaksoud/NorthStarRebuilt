# NorthStarRebuilt Continuous Integration (CI) Pipeline Guide

## 1. CI Architecture Overview

NorthStarRebuilt uses **GitHub Actions** to implement a defense-in-depth, fail-fast Continuous Integration system for its `.NET 10` Modular Monolith (`NorthStarRebuilt.slnx`, 65 projects: 40 production + 25 test projects, 9 EF Core `DbContext`s).

Every change proposed to `master` is validated across:
- **Build reproducibility & dependency integrity**: Pinned `.NET 10` SDK (`global.json`), `NuGet.config` package source mapping, locked dependency restoration (`--locked-mode` + `packages.lock.json`), deterministic Release builds (`ContinuousIntegrationBuild=true`), and `NuGetAudit` failing on High/Critical advisories (`NU1903`, `NU1904`).
- **Automated testing**: Non-overlapping execution of fast unit/search-evaluation tests, dedicated application security regression tests (`NorthStar.Security.Tests`), and full SQL Server + Testcontainers Redis integration tests with zero silent skips.
- **Database schema integrity**: EF Core pending model change detection (`has-pending-model-changes`), fresh + idempotent migration execution against disposable SQL Server, and commit-traceable idempotent SQL script artifacts with SHA-256 checksums across all 9 `DbContext`s.
- **Container & supply chain security**: Multi-stage non-root Docker build, container runtime `/health/live` smoke verification, Trivy OS + library vulnerability scanning (`HIGH,CRITICAL`), CycloneDX SBOM generation, Gitleaks secret scanning, Trivy IaC/filesystem scanning, and CodeQL C# SAST.
- **Single required branch protection check**: `CI Gate` aggregates all mandatory jobs and fails on any failure, cancellation, or unexpected skip.

---

## 2. Workflow Architecture Diagram

```mermaid
flowchart TD
    Trigger["Triggers: push(master) | pull_request(master) | merge_group | workflow_dispatch"]
    Trigger --> Build["build\n(Restore --locked-mode, NuGetAudit, Release Build)"]
    Trigger --> Secrets["secrets-scan\n(Gitleaks full history)"]

    Build --> Fast["fast-tests\n(13 Unit + Catalog Search/Eval\nTRX + Cobertura)"]
    Build --> Security["security-tests\n(NorthStar.Security.Tests\nTRX + Cobertura)"]
    Build --> Integration["integration-tests\n(11 SQL Server + Testcontainers Redis\nTRX + Cobertura)"]
    Build --> EfMig["ef-migrations\n(9 DbContexts Drift Check + Apply +\nIdempotent SQL Artifacts)"]
    Build --> Docker["docker\n(Buildx + Non-root /health/live Smoke +\nTrivy HIGH/CRITICAL + CycloneDX SBOM)"]

    Fast --> Coverage["coverage-report\n(ReportGenerator: Cobertura + HTML + Summary)"]
    Security --> Coverage
    Integration --> Coverage

    Build --> Gate["CI Gate\n(Single Required Branch Protection Check)"]
    Secrets --> Gate
    Fast --> Gate
    Security --> Gate
    Integration --> Gate
    EfMig --> Gate
    Docker --> Gate

    Manual["Manual / Weekly Schedule\n(.github/workflows/live-integration.yml)"] --> Live["live-integration Environment\n(Stripe Test Mode / Google Gemini Live)"]
    SecTrigger["push | pull_request | Weekly\n(.github/workflows/security.yml)"] --> DeepSec["Trivy Config/FS + CodeQL C# SAST"]
```

---

## 3. Workflow Triggers & Concurrency

| Workflow | File | Triggers | Concurrency Policy |
| :--- | :--- | :--- | :--- |
| **CI** | `.github/workflows/ci.yml` | `push` (`master`), `pull_request` (`master`), `merge_group`, `workflow_dispatch` | Cancels in-progress runs for the same PR only (`cancel-in-progress: ${{ github.event_name == 'pull_request' }}`); never cancels `master` builds. |
| **Security Analysis** | `.github/workflows/security.yml` | `push` (`master`), `pull_request` (`master`), weekly Monday `04:00 UTC`, `workflow_dispatch` | Cancels obsolete PR runs only. |
| **Live External Integration** | `.github/workflows/live-integration.yml` | `workflow_dispatch` (explicit inputs), weekly Monday `03:00 UTC` (Stripe Test Mode only) | `cancel-in-progress: false` to avoid interrupting live external API cleanup. |

---

## 4. Job Responsibilities & Dependency Graph

All CI jobs execute on pinned `ubuntu-24.04` GitHub-hosted runners with least-privilege default `permissions: contents: read` and third-party actions pinned to full 40-character commit SHAs.

| Job ID | Display Name | Depends On | Mandatory for `CI Gate` | Timeout |
| :--- | :--- | :--- | :---: | :---: |
| `build` | Build & NuGet Audit | — | Yes | 15m |
| `secrets-scan` | Secret Scan (Gitleaks) | — | Yes | 10m |
| `fast-tests` | Fast Tests (Unit & Search Eval) | `build` | Yes | 15m |
| `security-tests` | Application Security Tests | `build` | Yes | 15m |
| `integration-tests` | SQL Server & Redis Integration Tests | `build` | Yes | 30m |
| `ef-migrations` | EF Core Migrations Gate (9 DbContexts) | `build` | Yes | 20m |
| `docker` | Docker Build, Runtime Smoke, Trivy & SBOM | `build` | Yes | 20m |
| `coverage-report` | Aggregated Coverage Report | `fast-tests`, `security-tests`, `integration-tests` | Reporting | 10m |
| `ci-gate` | **CI Gate** | All 7 mandatory jobs | **Branch Ruleset Target** | 5m |

### Build Strategy Decision (Independent Rebuild with Warm NuGet Cache vs Binary Artifact Sharing)
Because `NorthStarRebuilt.slnx` contains 65 projects, sharing raw `bin/` and `obj/` directories across 4 downstream runners transfers hundreds of megabytes of artifacts and is vulnerable to MSBuild absolute-path invalidation. Instead, `build` validates the full solution first and warms the `~/.nuget/packages` cache keyed by `global.json`, `Directory.Build.props`, `NuGet.config`, and `**/packages.lock.json`; downstream jobs restore in `--locked-mode` from cache and compile only what they need.

---

## 5. Local Development Prerequisites & Required SDK

- **.NET SDK**: Pinned in `global.json` to **`10.0.405`** (`rollForward: latestFeature`, `allowPrerelease: false`). This prevents unintended drift to `.NET 11` SDKs while staying aligned with `net10.0` and `mcr.microsoft.com/dotnet/sdk:10.0`.
- **EF Core CLI**: Restored via `.config/dotnet-tools.json` (`dotnet-ef` `10.0.14`).
- **Docker Desktop / Engine**: Required locally for Testcontainers (`redis:8-alpine`), container builds, or disposable SQL Server.
- **SQL Server (Local)**: Windows LocalDB (`(localdb)\MSSQLLocalDB` / `(localdb)\TestDB`) or Docker SQL Server via `NORTHSTAR_TEST_SQLSERVER`.

---

## 6. Local Build & Verification Commands

### Quick All-in-One Local Verification (Windows PowerShell)
```powershell
./scripts/ci/verify-local.ps1
./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
./scripts/ci/verify-local.ps1 -IncludeIntegration
```

### Standard CLI Commands
```bash
# Verify active SDK matches global.json
dotnet --version

# Reproducible locked restore (runs NuGetAudit across all 65 projects)
dotnet restore NorthStarRebuilt.slnx --locked-mode

# Deterministic Release build
dotnet build NorthStarRebuilt.slnx -c Release --no-restore

# Vulnerability audit report
dotnet list NorthStarRebuilt/NorthStarRebuilt.csproj package --vulnerable --include-transitive
```

> **Updating `packages.lock.json`**: Whenever you intentionally add, remove, or update a NuGet package, run `dotnet restore NorthStarRebuilt.slnx --force-evaluate` and commit the updated `packages.lock.json` file(s).

---

## 7. Test Categorization & Execution Manifest

Every one of the **25 test projects** belongs to a single, non-overlapping CI execution path:

| CI Job | Projects / Scope | External Dependencies | Required Env Vars | Filter / Guard |
| :--- | :--- | :--- | :--- | :--- |
| **`fast-tests`** | 6 `NorthStar.Domain.*.Tests` + 7 `NorthStar.Application.*.Tests` + in-memory tests in `NorthStar.Infrastructure.Catalog.Tests` (`SearchEvaluationTests`, `SemanticSearchTests`, `InfrastructureTests`) | None (in-memory) | None | `Category!=LiveIntegration&FullyQualifiedName!~MigrationTests` for `Infrastructure.Catalog.Tests`; `--fail-on-skipped` |
| **`security-tests`** | `NorthStar.Security.Tests` | None (`Server=unused` `WebApplicationFactory`) | None | Full suite; `--fail-on-skipped` |
| **`integration-tests`** | 11 projects: `Admin.Tests`, `Api.Catalog.Tests`, `Infrastructure.Auth.Tests`, `Infrastructure.Caching.Tests`, `Infrastructure.Catalog.Tests` (`MigrationTests`), `Integration.{Cart,Inventory,Orders,Payments,Wishlist}.Tests`, `Persistence.Catalog.Tests` | Disposable SQL Server (`mcr.microsoft.com/mssql/server:2025-CU9-ubuntu-24.04`) + Docker Daemon (`Testcontainers.Redis` `redis:8-alpine`) | `NORTHSTAR_TEST_SQLSERVER`, `NORTHSTAR_REQUIRE_SQLSERVER=true`, `NORTHSTAR_TEST_MAX_SQL_PROCESSES=2` | `Category!=LiveIntegration` on `Payments`; `FullyQualifiedName~MigrationTests` on `Catalog`; `--fail-on-skipped` |
| **`live-integration.yml`** | `StripeTestModeSmokeTests` (`Category=LiveIntegration`), `GoogleGeminiLiveIntegrationTests` (`Category=LiveIntegration`) | Live Stripe Sandbox API / Live Google Gemini API | `NORTHSTAR_STRIPE_TEST_API_KEY` (`rk_test_*`/`sk_test_*`) or `NORTHSTAR_RUN_LIVE_GEMINI_TESTS=true` + `SemanticSearch__ApiKey` | Excluded from PR CI; explicit opt-in with real xUnit `Skip` semantics |

### Running Suites Locally
```bash
# Linux / macOS / Git Bash
bash scripts/ci/run-tests.sh fast TestResults/fast
bash scripts/ci/run-tests.sh security TestResults/security
NORTHSTAR_TEST_SQLSERVER="Server=127.0.0.1,14330;Database=master;User Id=sa;Password=<pwd>;Encrypt=True;TrustServerCertificate=True" \
  bash scripts/ci/run-tests.sh integration TestResults/integration
```

---

## 8. SQL Server & Redis Integration Setup

- **SQL Server in CI**: Runs as a GitHub Actions service container using pinned image `mcr.microsoft.com/mssql/server:2025-CU9-ubuntu-24.04` with health checks (`/opt/mssql-tools18/bin/sqlcmd`). Ephemeral CI-only credentials are used so fork PRs and Dependabot PRs run mandatory integration tests safely without repository secrets.
- **No Silent Skips**: Setting `NORTHSTAR_REQUIRE_SQLSERVER=true` disables fallback skipping in both `SqlServerTestDatabase` and `AdminSqlServerFactAttribute`. Combined with `scripts/ci/summarize-trx.py --fail-on-skipped`, any missing database infrastructure causes an immediate, actionable job failure.
- **Redis in CI**: Preserves `Testcontainers.Redis` (`redis:8-alpine`) via `RedisTestContainerFixture`. `ubuntu-24.04` provides a native Docker daemon, avoiding a redundant static Redis service container and preserving container-per-collection isolation.

---

## 9. Environment Variables Reference

| Variable | Scope | Purpose |
| :--- | :--- | :--- |
| `CI` | Build | Enables `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>` in `Directory.Build.props`. |
| `NORTHSTAR_TEST_SQLSERVER` | Integration tests | Connection string to disposable SQL Server `master` database. |
| `NORTHSTAR_REQUIRE_SQLSERVER` | Integration tests | When `true`, forbids SQL Server test attributes from skipping if SQL Server is unreachable. |
| `NORTHSTAR_TEST_MAX_SQL_PROCESSES` | Integration tests | Caps concurrent heavy SQL test host processes (set to `2` on GitHub runners). |
| `ConnectionStrings__Catalog` | EF Core CLI | Required by design-time `IDesignTimeDbContextFactory` implementations. |
| `NORTHSTAR_STRIPE_TEST_API_KEY` | Live workflow only | Restricted Stripe test-mode key (`rk_test_*` or `sk_test_*`); non-test keys are rejected. |
| `NORTHSTAR_RUN_LIVE_GEMINI_TESTS` | Live workflow only | Set to `true` along with `SemanticSearch__ApiKey` to run live Gemini connectivity tests. |

---

## 10. EF Core Migration Validation (9 DbContexts)

Validated in `.github/workflows/ci.yml` (`ef-migrations` job) via `scripts/ci/validate-ef-migrations.sh`:

| Order | Module | DbContext | Migration Project |
| :-: | :--- | :--- | :--- |
| 1 | Logging | `LoggingDbContext` | `NorthStarRebuilt` |
| 2 | Auth | `AuthDbContext` | `NorthStar.Infrastructure.Auth` |
| 3 | Audit | `AuditDbContext` | `NorthStar.Infrastructure.Admin` |
| 4 | Catalog | `CatalogDbContext` | `NorthStar.Infrastructure.Catalog` |
| 5 | Cart | `CartDbContext` | `NorthStar.Infrastructure.Cart` |
| 6 | Wishlist | `WishlistDbContext` | `NorthStar.Infrastructure.Wishlist` |
| 7 | Inventory | `InventoryDbContext` | `NorthStar.Infrastructure.Inventory` |
| 8 | Orders | `OrdersDbContext` | `NorthStar.Infrastructure.Orders` |
| 9 | Payments | `PaymentsDbContext` | `NorthStar.Infrastructure.Payments` |

Checks performed:
1. `dotnet tool restore` (installs pinned `dotnet-ef` `10.0.14`).
2. `dotnet ef migrations has-pending-model-changes` for all 9 contexts — fails if any entity configuration changed without a migration.
3. `dotnet ef migrations script --idempotent` for all 9 contexts + SHA-256 manifest (`checksums.sha256`), uploaded as `ef-migrations-<commit-sha>`.
4. `dotnet ef database update` applied twice against a fresh disposable SQL Server database (fresh apply + idempotent re-run).

---

## 11. Docker Validation & Container Security

`Dockerfile` enforces:
- Multi-stage build on `mcr.microsoft.com/dotnet/sdk:10.0` and `mcr.microsoft.com/dotnet/aspnet:10.0`.
- `dotnet restore --locked-mode` **without** weakening `NuGetAuditLevel` (same `moderate` / `NU1903;NU1904` policy as local and CI).
- Non-root runtime execution (`USER $APP_UID`, verified in CI with `id -u != 0`).
- OCI labels (`org.opencontainers.image.revision`, `org.opencontainers.image.source`) for commit traceability.
- Built-in `HEALTHCHECK` against `http://127.0.0.1:8080/health/live`, verified in CI by booting the built container and asserting HTTP `200`.
- **Trivy** scans OS packages and .NET libraries and fails on `HIGH` or `CRITICAL` vulnerabilities.
- **Anchore SBOM Action** generates a CycloneDX JSON SBOM (`sbom-<sha>.cdx.json`) attached to the workflow run.

---

## 12. Security Scanning & Coverage Reporting

- **NuGet Supply Chain**: `NuGet.config` enforces `<packageSourceMapping>` (`nuget.org` only); `Directory.Build.props` enforces `NuGetAudit=true`, `NuGetAuditMode=all`, `NuGetAuditLevel=moderate`, `NU1903`/`NU1904` as errors, and `RestorePackagesWithLockFile=true`.
- **Secret Scanning**: `gitleaks/gitleaks-action` runs with `fetch-depth: 0` on every push and PR. (Free for personal GitHub accounts; if migrated to an Organization later, configure `GITLEAKS_LICENSE` or invoke the open-source Gitleaks CLI binary directly.)
- **IaC, Filesystem & SAST**: `.github/workflows/security.yml` runs Trivy (`config` + `fs`) and **Roslyn Security SAST (`.NET 10`)** (`-p:AnalysisModeSecurity=All`, SARIF 2.1 output aggregated and enforced by `scripts/ci/summarize-sarif.py`) on every push, PR, and weekly schedule — completely free and license-compliant for private repositories. **CodeQL SAST (C#)** automatically activates when the repository is `public` or when GitHub Code Security is enabled (`vars.ENABLE_CODEQL = 'true'`).
- **Code Coverage**: `coverlet.collector@10.1.1` is injected centrally for all `IsTestProject == 'true'` projects via `Directory.Build.props`. Coverage excludes test assemblies (`[*.Tests]*`) and EF Core generated migrations (`**/Migrations/**/*.cs`). `coverage-report` aggregates Cobertura XML into HTML and GitHub Step Summary tables via `ReportGenerator`.
  - **Recommended Incremental Coverage Policy**: Establish the first full-run baseline from `coverage-report-<sha>` on `master`, then enforce **>= 70% line coverage on newly added/modified production code** in PR reviews before setting global thresholds.

---

## 13. Build Artifacts & Retention

| Artifact Name | Produced By | Retention | Purpose |
| :--- | :--- | :---: | :--- |
| `test-results-fast-<sha>` | `fast-tests` | 14 days | TRX results + Cobertura XML for unit & search eval suites |
| `test-results-security-<sha>` | `security-tests` | 14 days | TRX results + Cobertura XML for security regression tests |
| `test-results-integration-<sha>` | `integration-tests` | 14 days | TRX results + Cobertura XML for SQL + Redis integration suites |
| `coverage-report-<sha>` | `coverage-report` | 30 days | Aggregated HTML + Cobertura + Markdown coverage report |
| `ef-migrations-<sha>` | `ef-migrations` | 30 days | 9 ordered idempotent SQL migration scripts + `checksums.sha256` |
| `sbom-<sha>` | `docker` | 30 days | CycloneDX JSON SBOM for the validated container image |
| `dotnet-security-sarif-<sha>` | `dotnet-security-analyzers` (`security.yml`) | 30 days | SARIF 2.1 security analyzer reports across all 40 production projects |

---

## 14. GitHub Branch Protection & Repository Governance

After the first successful run of `.github/workflows/ci.yml` on GitHub (so the `CI Gate` check name is registered):

1. Open **Repository Settings → Rules → Rulesets → New branch ruleset**.
2. **Target branch**: `master` (default branch).
3. Enable:
   - **Restrict deletions** (prevent deleting `master`).
   - **Block force pushes**.
   - **Require a pull request before merging** (set approvals to `0` while solo or `1+` when collaborating, and enable **Require conversation resolution before merging**).
   - **Require status checks to pass**: add **`CI Gate`** (and enable **Require branches to be up to date before merging** or enable GitHub Merge Queue).
4. Enable **Settings → Code security**: Dependabot alerts, Dependabot security updates, Secret scanning, and Push protection.
5. Create GitHub Environment **`live-integration`** (with deployment branch policy restricted to `master`) and add secrets only if running `.github/workflows/live-integration.yml`:
   - `NORTHSTAR_STRIPE_TEST_API_KEY` (restricted `rk_test_*` key only — never a live `sk_live_*` key).
   - `NORTHSTAR_GEMINI_API_KEY` (optional, for manual live Gemini checks).
6. `.github/CODEOWNERS` protects workflows, build/NuGet config, Dockerfiles, Auth/Admin/Payments modules, and `**/Migrations/`.

---

## 15. Troubleshooting Common Failures

| Symptom | Likely Cause | Resolution |
| :--- | :--- | :--- |
| `error NU1004: The packages lock file is inconsistent` | A `.csproj` dependency changed without updating `packages.lock.json` | Run `dotnet restore NorthStarRebuilt.slnx --force-evaluate` and commit updated lock files. |
| `error NU1903 / NU1904` during restore or Docker build | Direct or transitive NuGet package has a High/Critical advisory | Patch the direct package or add a minimal patched transitive `<PackageReference>` pin (never suppress `NU1903`/`NU1904`). |
| `ef-migrations` fails with pending model changes | EF Core entity/configuration modified without creating a migration | Run `dotnet ef migrations add <Name> --context <Ctx> --project <Proj> --startup-project NorthStarRebuilt`. |
| Local `dotnet ef` says `Run "dotnet tool restore"` after moving `NUGET_PACKAGES` | Stale entry in `~/.dotnet/toolResolverCache/1/dotnet-ef` | Delete `~/.dotnet/toolResolverCache/1/dotnet-ef` and re-run `dotnet tool restore`. |
| VSTest fails parsing `--settings` on Windows | Workspace folder path contains `&` (e.g., `NorthStarRebuiltAPI&UI`) | Use inline `-- DataCollectionRunSettings...` flags (already implemented in `scripts/ci/run-tests.sh` and `verify-local.ps1`). |
| `integration-tests` fails on SQL Server connection | Disposable SQL container failed healthcheck or wrong `NORTHSTAR_TEST_SQLSERVER` | Check `sqlserver` service logs; remember `NORTHSTAR_REQUIRE_SQLSERVER=true` intentionally forbids silent skips. |

---

## 16. Maintenance, Dependency Updates & Future CPM Migration

- **Automated Updates**: `.github/dependabot.yml` opens grouped weekly PRs on Mondays (06:00 UTC) for `nuget`, `github-actions` (updates SHA-pinned actions automatically), and `docker`.
- **Central Package Management (`Directory.Packages.props`)**: Deferred intentionally as a standalone PR (requires updating all 65 `.csproj` files simultaneously and should not be mixed with active feature work). When ready, adopt `ManagePackageVersionsCentrally=true` + `CentralPackageTransitivePinningEnabled=true` in a dedicated PR and re-run `dotnet restore --force-evaluate`.
- **Progressive Warning Policy**: `AnalysisLevel=latest-recommended` is enabled with `CA1848`/`CA1873` as suggestions and `CA1707` disabled in test projects. Once existing `CA*` warnings are triaged to zero, promote `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` in `Directory.Build.props`.

---

## 17. Future Continuous Delivery (CD) Integration Strategy

CI responsibilities end at validated, immutable, commit-traceable outputs. A future `.github/workflows/cd.yml` can consume CI outputs without rebuilding different binaries:

1. **Image Publishing (GHCR)**: On merge to `master` (or semver tag `v*.*.*`), push the validated container image to `ghcr.io/mahmoud-abdalmaksoud/northstar-api` tagged by immutable digest + `sha-<commit>` + semver.
2. **Provenance & Attestation**: Attach SLSA build provenance (`actions/attest-build-provenance`) and CycloneDX SBOM attestation (`actions/attest-sbom`) to the pushed GHCR image digest.
3. **Database Rollouts**: Consume the commit-matched `ef-migrations-<sha>` idempotent SQL scripts (or EF Core migration bundles generated from the same commit) in a dedicated pre-deployment job targeting Staging/Production — keeping runtime `HostCommand` initialization restricted to `Development`.
4. **Progressive Promotion**: Deploy by immutable image digest to GitHub Environment `staging` → run post-deploy smoke checks (`/health/live`, `/health/ready`, `/api/health`) → require manual approval on GitHub Environment `production` → promote the exact same digest with automated rollback to the previous healthy digest if readiness probes fail.
