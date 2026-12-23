# Contributing to NorthStarRebuilt

Thank you for your interest in contributing to **NorthStarRebuilt**! This guide covers the conventions, local verification steps, and pull request workflow used in this repository.

## Table of Contents

- [Code & Security Policies](#code--security-policies)
- [Prerequisites](#prerequisites)
- [Local Development Workflow](#local-development-workflow)
- [Branching & Commit Conventions](#branching--commit-conventions)
- [Dependencies & Lockfiles](#dependencies--lockfiles)
- [Database & EF Core Migrations](#database--ef-core-migrations)
- [Testing & Local Verification](#testing--local-verification)
- [Pull Request Checklist](#pull-request-checklist)

---

## Code & Security Policies

- **Security vulnerabilities:** Do **not** open a public issue or pull request for security vulnerabilities. Follow [`SECURITY.md`](SECURITY.md) to report issues privately via GitHub Private Vulnerability Reporting.
- **Secrets:** Never commit `.env` files, API keys, passwords, certificates, or real connection strings. Use [`.env.example`](.env.example) as a template for local configuration.

## Prerequisites

- **.NET SDK:** Pinned in [`global.json`](global.json) to `10.0.405` (`rollForward: latestFeature`, prereleases disallowed).
- **EF Core CLI:** Restored locally via [`.config/dotnet-tools.json`](.config/dotnet-tools.json) (`dotnet tool restore`).
- **Docker Desktop / Engine:** Required for running the full backing-service stack and Redis Testcontainers integration tests.
- **SQL Server:** LocalDB (Windows) or Docker SQL Server via `NORTHSTAR_TEST_SQLSERVER` for integration tests.

## Local Development Workflow

1. Fork or branch from `master`:

   ```bash
   git checkout -b feat/short-description
   ```

2. Keep changes focused and minimal. Respect the vertical module boundaries under `src/` (`Admin`, `Auth`, `Cart`, `Catalog`, `Inventory`, `Orders`, `Payments`, `Wishlist`, `Shared`, `Host`).
3. Follow the formatting and analyzer rules in [`.editorconfig`](.editorconfig) and [`Directory.Build.props`](Directory.Build.props).

## Branching & Commit Conventions

- **Branch naming:** Use descriptive prefixes such as `feat/...`, `fix/...`, `docs/...`, `refactor/...`, `test/...`, `chore/...`, or `ci/...`.
- **Commit messages:** Follow **Conventional Commits**, matching repository history:
  - `feat(catalog): add search synonym normalization`
  - `fix(release): create release-bundle directory before generating CycloneDX SBOM`
  - `docs: fix stale README links after src/ restructure`
  - `chore(deps): ...`
- **Co-authored commits:** When collaborating with another contributor via pairing, include Git's standard trailer with their verified name and email:

  ```text
  Co-authored-by: Collaborator Name <email@example.com>
  ```

## Dependencies & Lockfiles

This repository uses locked NuGet restores (`--locked-mode`) and package source mapping (`NuGet.config`).

- Avoid introducing unnecessary dependencies.
- After any intentional package update, regenerate and commit all updated lockfiles:

  ```bash
  dotnet restore NorthStarRebuilt.slnx --force-evaluate
  ```

- Builds fail on High/Critical `NuGetAudit` advisories (`NU1903`, `NU1904`).

## Database & EF Core Migrations

If you modify any entity model across the 9 EF Core `DbContext`s:

1. Generate a migration in the corresponding `*.Persistence.*` project.
2. Verify zero pending model drift across all `DbContext`s:

   ```powershell
   # Windows
   ./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
   ```

   ```bash
   # Linux / macOS / Git Bash
   bash scripts/ci/validate-ef-migrations.sh check
   ```

## Testing & Local Verification

Run the local verification suite before opening a pull request:

```powershell
# Windows (build + fast unit/search-eval + security tests)
./scripts/ci/verify-local.ps1

# Optional flags:
./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
./scripts/ci/verify-local.ps1 -IncludeIntegration
```

```bash
# Linux / macOS / Git Bash (after dotnet build -c Release)
bash scripts/ci/run-tests.sh fast TestResults/fast
bash scripts/ci/run-tests.sh security TestResults/security
```

For integration tests, ensure Docker is running and `NORTHSTAR_TEST_SQLSERVER` is configured.

## Pull Request Checklist

- Target branch is `master`.
- Fill out the checklist in [`.github/PULL_REQUEST_TEMPLATE.md`](.github/PULL_REQUEST_TEMPLATE.md).
- Ensure all checks in the **`CI Gate`** workflow pass (build, secret scan, fast tests, security tests, integration tests, EF migrations gate, and Docker build/scan).
- Changes affecting paths listed in [`.github/CODEOWNERS`](.github/CODEOWNERS) require owner awareness/review per repository governance.
