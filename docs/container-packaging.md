# Container Packaging & Production Build Engineering

## 1. Publishing Mode Evaluation

NorthStarRebuilt targets `.NET 10` (`net10.0`) pinned via `global.json` (`10.0.405`, `rollForward: latestFeature`, `allowPrerelease: false`).

| Publish Mode | Evaluation | Decision |
| :--- | :--- | :--- |
| **Framework-Dependent Deployment (FDD)** | Uses the ASP.NET Core 10 shared runtime already present in `mcr.microsoft.com/dotnet/aspnet:10.0-noble`. Produces a small application layer, preserves base-image runtime security patching via Dependabot, and avoids duplicating ~90 MB of runtime binaries. | **Selected (Canonical)** |
| **Self-Contained Deployment (SCD)** | Bundles the entire .NET runtime into `/app/publish`, inflating image size by ~80-100 MB and increasing Trivy OS/library scan surface with no benefit inside an official `dotnet/aspnet` container. | Rejected |
| **ReadyToRun (R2R)** | Pre-compiles IL to native code for a specific RID (`linux-x64`), trading ~30-50% larger publish size and longer build times for faster cold start. Not justified for a long-lived web API without measured cold-start SLA pressure. | Deferred (Re-evaluate only with cold-start profiling data) |

### Canonical Publish Command
```bash
dotnet restore src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj --locked-mode

dotnet publish src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj \
  -c Release \
  -o /app/publish \
  --no-restore \
  -p:ContinuousIntegrationBuild=true \
  -p:Version="1.0.0" \
  -p:SourceRevisionId="<40-char-commit-sha>"
```

### Publish Output Guarantees
- **Deterministic**: `<Deterministic>true</Deterministic>` and `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>`.
- **Locked dependencies**: `--locked-mode` enforces exact match against committed `packages.lock.json` files and fails on High/Critical advisories (`NU1903`, `NU1904`).
- **No development artifacts or secrets**: `src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj` sets `<Content Update="appsettings.Development.json" CopyToPublishDirectory="Never" />` and `Dockerfile` defensively removes `/app/publish/appsettings.Development.json`. Development settings (LocalDB strings, Debug logging, `StaffJwt:RequireMfa=false`) never ship in production artifacts.

## 2. Multi-Stage Dockerfile Architecture

`Dockerfile` uses BuildKit (`# syntax=docker/dockerfile:1.7`) with two strictly isolated stages:

1. **Build Stage (`mcr.microsoft.com/dotnet/sdk:10.0-noble`)**:
   - Copies root build manifests (`global.json`, `Directory.Build.props`, `NuGet.config`, `.editorconfig`) and `src/` only (`.dockerignore` excludes `tests/`, `docs/`, `scripts/`, `.git/`, `.env*`, `artifacts/`, `TestResults/`).
   - Uses BuildKit cache mount (`--mount=type=cache,id=northstar-nuget,target=/root/.nuget/packages`) for fast locked restores and Release publishes without persisting NuGet caches in image layers.
2. **Runtime Stage (`mcr.microsoft.com/dotnet/aspnet:10.0-noble`)**:
   - Contains **zero** SDKs, compilers, or build tools.
   - Installs only `curl` (`--no-install-recommends`) for container `HEALTHCHECK`, cleaning `/var/lib/apt/lists/*` in the same layer.
   - Copies `/app/publish` and `docker-entrypoint.sh` owned by `root:root` with read-only permissions (`chmod -R a-w /app`, `chmod 0555 /app/docker-entrypoint.sh`) so the non-root runtime user cannot modify application binaries.
   - Runs as non-root `USER $APP_UID` (UID `1654` on Ubuntu Noble `dotnet/aspnet` images).
   - Defaults to `ASPNETCORE_ENVIRONMENT=Production`, `ASPNETCORE_HTTP_PORTS=8080`, `DOTNET_EnableDiagnostics=0`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`.

## 3. Signal Handling & Entrypoint

`docker-entrypoint.sh` executes `exec dotnet /app/NorthStarRebuilt.dll --urls http://0.0.0.0:8080`:
- Using `exec` replaces the shell process so `dotnet` runs as **PID 1** and receives `SIGTERM`/`SIGINT` directly from the container orchestrator for graceful shutdown.
- Automatic module migrations inside `docker-entrypoint.sh` are strictly gated on `ASPNETCORE_ENVIRONMENT=Development` (enforced both in the shell script and in `HostCommand.cs`). Production containers **never** auto-migrate schemas on startup.

## 4. OCI Image Metadata Labels

All 7 standard OCI labels are populated from build arguments (`APP_VERSION`, `SOURCE_COMMIT`, `BUILD_DATE`):

| OCI Label | Source |
| :--- | :--- |
| `org.opencontainers.image.title` | `NorthStarRebuilt API` |
| `org.opencontainers.image.description` | `NorthStarRebuilt .NET 10 Modular Monolith E-Commerce API` |
| `org.opencontainers.image.version` | `${APP_VERSION}` (SemVer) |
| `org.opencontainers.image.revision` | `${SOURCE_COMMIT}` (40-char Git SHA) |
| `org.opencontainers.image.created` | `${BUILD_DATE}` (ISO-8601 UTC) |
| `org.opencontainers.image.source` | `https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt` |
| `org.opencontainers.image.licenses` | `MIT` |

## 5. Health Checks & Runtime Verification

| Endpoint | Purpose | Auth / Rate Limit | Expected Production Behavior |
| :--- | :--- | :--- | :--- |
| `GET /health/live` | Container liveness (`Dockerfile` `HEALTHCHECK`) | Anonymous, rate-limited | HTTP `200` when Kestrel process is alive (no external dependency checks) |
| `GET /health/ready` | Readiness probe (SQL Server + Redis) | Anonymous, rate-limited | HTTP `200` when SQL Server is healthy (Redis degraded is non-fatal); HTTP `503` if SQL Server is unreachable |
| `GET /api/health` | Structured JSON health diagnostics | Anonymous, rate-limited | JSON summary of check statuses and durations without leaking connection strings or credentials |

### Local Build & Verification
```powershell
./scripts/release/verify-pre-cd.ps1 -Version "1.0.0" -IncludeDocker
```
