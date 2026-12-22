# Container Registry Readiness (GHCR)

## 1. Target Registry & Repository

- **Registry**: GitHub Container Registry (`ghcr.io`)
- **Repository**: `ghcr.io/<owner>/northstarrebuilt` (dynamically lowercased from `GITHUB_REPOSITORY`, i.e., `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt`)

## 2. Authentication & Least-Privilege Security

- **Authentication**: Uses the ephemeral workflow `GITHUB_TOKEN` via `docker/login-action` pinned to its 40-character commit SHA. No long-lived Personal Access Tokens (PATs) are stored or required.
- **Least-Privilege Permissions**:
  - Top-level workflow default is `permissions: contents: read`.
  - `packages: write` is granted **only** on `build-verify-and-publish-image` inside `.github/workflows/release.yml`.
  - `.github/workflows/ci.yml` never requests `packages: write` and always sets `push: false`.
- **Untrusted Context Isolation**:
  - `.github/workflows/release.yml` never triggers on `pull_request` or `pull_request_target`.
  - Publishing is only authorized from semantic version tags (`v*.*.*`) on commits that are verified ancestors of `origin/master`, or explicit `workflow_dispatch` with `publish_to_ghcr: true` on `master`.
- **Verify Before Push**:
  - The image is first built locally (`push: false`, `load: true`), verified for non-root UID, all 7 OCI labels, absence of `appsettings.Development.json`, `/health/live` HTTP 200 smoke test, and Trivy `HIGH,CRITICAL` scan (`exit-code: 1`).
  - Only if every verification gate passes is the image pushed to `ghcr.io`.

## 3. Image Tagging Policy

| Tag Pattern | Example | Applied When | Mutable? |
| :--- | :--- | :--- | :---: |
| `sha-<12-char-commit>` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:sha-a52746f6e8fb` | Every release | No (unique per commit) |
| `<MAJOR>.<MINOR>.<PATCH>` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:1.0.0` | Every stable release | No (immutable release policy) |
| `<MAJOR>.<MINOR>.<PATCH>-<pre>` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:1.1.0-rc.1` | Pre-release tags | No |
| `<MAJOR>.<MINOR>` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:1.0` | Stable releases only | Yes (tracks latest patch) |
| `<MAJOR>` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:1` | Stable releases only | Yes (tracks latest minor) |
| `latest` | `ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt:latest` | **Stable non-prerelease tags on `master` only** | Yes |

> **Pre-release Guard**: Pre-release tags (e.g., `v1.1.0-rc.1`) **never** move `latest`, `<MAJOR>`, or `<MAJOR>.<MINOR>` tags.

## 4. Immutable Image Identity (Build Once, Deploy Many)

Mutable tags (`latest`, `1.0`) are convenience pointers for discovery only. The **canonical release identity** for all future Continuous Delivery (CD) environments (Staging and Production) is the OCI manifest digest captured immediately upon push:

```text
ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<64-hex-digest>
```

- Captured from `docker/build-push-action` output (`steps.push_image.outputs.digest`).
- Recorded in `release-manifest.json` (`image.digest` and `image.immutableRef`).
- Bound cryptographically to both the SLSA Build Provenance attestation and the CycloneDX SBOM attestation.

## 5. Manual Pull & Inspection

```bash
# Authenticate to GHCR (only required if package visibility is private)
echo "$GHCR_TOKEN" | docker login ghcr.io -u <username> --password-stdin

# Pull by immutable digest (recommended for CD)
docker pull ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest>

# Inspect embedded OCI metadata labels
docker inspect --format '{{json .Config.Labels}}' \
  ghcr.io/mahmoud-abdalmaksoud/northstarrebuilt@sha256:<digest>
```

## 6. Failure Scenarios & Recovery

| Symptom | Likely Cause | Resolution |
| :--- | :--- | :--- |
| `403 Forbidden` pushing to `ghcr.io` | Repository Settings → Actions → General → Workflow permissions restricted, or existing GHCR package not linked to repository | Ensure `GITHUB_TOKEN` has `packages: write` enabled in workflow permissions and verify package visibility/repository link in GitHub Packages settings. |
| Push skipped during `workflow_dispatch` | `publish_to_ghcr` defaulted to `false` (safe dry-run mode) | Re-run with `publish_to_ghcr: true` or push the annotated Git tag `vX.Y.Z`. |
| Digest mismatch between environments | Mutable tag (`latest`) was used instead of digest | Always deploy using `image.immutableRef` (`@sha256:...`) from `release-manifest.json`. |
