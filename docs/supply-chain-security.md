# Supply-Chain Security, SBOM & Artifact Attestation

## 1. Defense-in-Depth Supply-Chain Controls

NorthStarRebuilt enforces cryptographic and static supply-chain controls across source code, dependencies, build pipelines, and container images:

| Layer | Control | Enforcement Mechanism |
| :--- | :--- | :--- |
| **Source & Secrets** | Full-history secret scanning | `gitleaks/gitleaks-action` (`fetch-depth: 0`) in `ci.yml` + GitHub Secret Scanning & Push Protection |
| **NuGet Dependencies** | Dependency confusion & CVE prevention | `NuGet.config` `<packageSourceMapping>` (`nuget.org` only), `--locked-mode` (`65` `packages.lock.json` files), `NuGetAuditMode=all`, `NU1903`/`NU1904` as build errors |
| **GitHub Actions** | Third-party action pinning | All third-party actions pinned to full 40-character commit SHAs; maintained by `.github/dependabot.yml` |
| **Static Analysis (SAST)** | Application security rules | `.NET 10` Roslyn Security Analyzers (`AnalysisModeSecurity=All`, SARIF 2.1, `--fail-on-findings`) + CodeQL C# SAST (`security.yml`) |
| **Container & IaC** | OS, library, and config scanning | Trivy (`config`, `fs`, and container `image` scans) failing on `HIGH,CRITICAL` with `ignore-unfixed: false` |
| **SBOM** | Software Bill of Materials | CycloneDX JSON (`anchore/sbom-action`) generated from the exact verified container image |
| **Provenance & Attestation** | Cryptographic image-to-commit binding | `actions/attest-build-provenance` (SLSA Build Provenance) + `actions/attest-sbom` bound to the exact GHCR image digest |

## 2. CycloneDX SBOM Generation & Traceability

- **Format**: CycloneDX JSON (`sbom-<version>.cdx.json` in releases; `sbom-<sha>.cdx.json` in CI).
- **Generation**: Produced by `anchore/sbom-action` directly against the verified container image before push.
- **Storage & Integrity**:
  1. Attached to the GHCR image digest via `actions/attest-sbom` (`push-to-registry: true`).
  2. Attached as a downloadable asset on the GitHub Release (`sbom-<version>.cdx.json`).
  3. Recorded with its SHA-256 digest and CycloneDX `specVersion` inside `release-manifest.json` and `release-checksums.sha256`.

## 3. Provenance Attestations & Verification

On every authorized release push to GHCR, `.github/workflows/release.yml` mints two Sigstore OIDC-signed in-toto attestations using GitHub's official attestation actions (`id-token: write`, `attestations: write`):

1. **Build Provenance Attestation** (`actions/attest-build-provenance`): Cryptographically binds the pushed OCI image digest (`sha256:...`) to the exact GitHub repository, workflow file, runner environment, and source commit SHA.
   > **SLSA Level Accuracy**: GitHub-hosted runners + `actions/attest-build-provenance` provide **SLSA Build Level 2** (hosted build platform + authenticated, non-falsifiable provenance signed via OIDC). Full SLSA Build Level 3 additionally requires isolated, hardened builder isolation guarantees beyond standard reusable workflow execution; therefore we do not claim SLSA Level 3 compliance without formal verification.
2. **SBOM Attestation** (`actions/attest-sbom`): Cryptographically binds `sbom-<version>.cdx.json` to the exact pushed OCI image digest.

### Verifying Attestations Before Deployment (CD Pre-Check)
```bash
# Verify SLSA Build Provenance for the exact immutable image digest
gh attestation verify \
  oci://ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest> \
  --owner mahmoud-abdalmaksoud

# Verify CycloneDX SBOM attestation
gh attestation verify \
  oci://ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest> \
  --owner mahmoud-abdalmaksoud \
  --predicate-type https://cyclonedx.org/bom
```

## 4. Vulnerability Management Policy

| Severity | Build / Release Gate | Remediation SLA | Policy |
| :--- | :---: | :--- | :--- |
| **CRITICAL** | **Hard Block** (`NU1904`, Trivy `exit-code: 1`) | Immediate (<= 24 hours) | Never silently ignored. Must be patched via package/base-image upgrade before release. |
| **HIGH** | **Hard Block** (`NU1903`, Trivy `exit-code: 1`) | <= 7 days | Blocks CI and Release pipelines. Transitive NuGet advisories must be pinned to patched versions. |
| **MODERATE** | Warning surfaced (`NuGetAuditLevel=moderate`) | <= 30 days | Triaged during weekly Dependabot maintenance cycle. |
| **LOW** | Informational | Best effort | Addressed opportunistically during routine updates. |

### Accepted Exceptions & Expiration
- Temporary exceptions for unfixed upstream OS CVEs (if ever required) must be documented in a version-controlled `.trivyignore.yaml` with:
  1. Exact CVE ID and justification why the vulnerable code path is not exploitable in NorthStarRebuilt.
  2. Explicit **expiration date (`expired_at`)** <= 30 days from approval.
  3. Tracking issue link and CODEOWNERS review approval.
- Expired exceptions automatically re-activate the Trivy failure gate.

### Image Rescanning Policy
- `.github/workflows/security.yml` runs automatically on a **weekly schedule (Mondays 04:00 UTC)** in addition to every PR and push to `master`.
- Before promoting a previously built image digest to Production, CD should re-run Trivy against `ghcr.io/<owner>/northstarrebuilt@sha256:<digest>` to catch zero-day CVEs disclosed after the release was cut.
