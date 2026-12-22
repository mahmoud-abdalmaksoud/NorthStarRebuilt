#!/usr/bin/env bash
# Validates EF Core migration consistency across all 9 NorthStarRebuilt DbContexts,
# optionally applies them to a disposable SQL Server database, and generates
# traceable idempotent SQL migration scripts with SHA-256 checksums.
set -euo pipefail

MODE="${1:-check}" # check | apply | all
COMMIT_SHA="${GITHUB_SHA:-local}"
OUT_DIR="${2:-artifacts/ef-migrations/${COMMIT_SHA}}"
CONFIGURATION="${CONFIGURATION:-Release}"

if [[ -z "${ConnectionStrings__Catalog:-}" ]]; then
  if [[ "$MODE" == "apply" || "$MODE" == "all" ]]; then
    echo "ERROR: ConnectionStrings__Catalog must be set to a disposable SQL Server when mode='$MODE'." >&2
    exit 1
  fi
  # Design-time factories require a syntactically valid connection string even for offline model checks.
  export ConnectionStrings__Catalog="Server=127.0.0.1,1433;Database=NorthStarDesignTime;User Id=sa;Password=DesignTimeOnly!123;Encrypt=True;TrustServerCertificate=True"
fi

# Ordered DbContext manifest: ModuleName|DbContext|MigrationProject
# Ordering matches docker-entrypoint.sh and cross-module schema initialization dependencies.
CONTEXTS=(
  "01-Logging|LoggingDbContext|src/Host/NorthStarRebuilt"
  "02-Auth|AuthDbContext|src/Auth/NorthStar.Infrastructure.Auth"
  "03-Audit|AuditDbContext|src/Admin/NorthStar.Infrastructure.Admin"
  "04-Catalog|CatalogDbContext|src/Catalog/NorthStar.Infrastructure.Catalog"
  "05-Cart|CartDbContext|src/Cart/NorthStar.Infrastructure.Cart"
  "06-Wishlist|WishlistDbContext|src/Wishlist/NorthStar.Infrastructure.Wishlist"
  "07-Inventory|InventoryDbContext|src/Inventory/NorthStar.Infrastructure.Inventory"
  "08-Orders|OrdersDbContext|src/Orders/NorthStar.Infrastructure.Orders"
  "09-Payments|PaymentsDbContext|src/Payments/NorthStar.Infrastructure.Payments"
)

mkdir -p "$OUT_DIR"

echo "Restoring local dotnet-ef tool manifest..."
dotnet tool restore

if [[ "$MODE" == "check" || "$MODE" == "all" ]]; then
  echo "=== Checking pending model changes and generating idempotent SQL scripts (9 DbContexts) ==="
  for entry in "${CONTEXTS[@]}"; do
    IFS='|' read -r module ctx proj <<< "$entry"
    echo "--> [$module] Checking drift for $ctx ($proj)..."
    dotnet ef migrations has-pending-model-changes \
      --context "$ctx" \
      --project "$proj" \
      --startup-project src/Host/NorthStarRebuilt \
      --configuration "$CONFIGURATION" \
      --no-build

    script_file="${OUT_DIR}/${module}-${ctx}.sql"
    echo "--> [$module] Generating idempotent SQL script -> $script_file"
    dotnet ef migrations script \
      --idempotent \
      --context "$ctx" \
      --project "$proj" \
      --startup-project src/Host/NorthStarRebuilt \
      --configuration "$CONFIGURATION" \
      --no-build \
      --output "$script_file"

    if [[ ! -s "$script_file" ]]; then
      echo "ERROR: Generated migration SQL script '$script_file' is empty." >&2
      exit 1
    fi
    if ! grep -q "MigrationsHistory" "$script_file" || ! grep -q "IF NOT EXISTS" "$script_file"; then
      echo "ERROR: Generated migration SQL script '$script_file' is missing idempotent MigrationsHistory / IF NOT EXISTS guards." >&2
      exit 1
    fi
  done

  echo "Generating and verifying SHA-256 manifest for migration scripts..."
  (
    cd "$OUT_DIR"
    if command -v sha256sum >/dev/null 2>&1; then
      sha256sum ./*.sql > checksums.sha256
      sha256sum -c checksums.sha256
    elif command -v shasum >/dev/null 2>&1; then
      shasum -a 256 ./*.sql > checksums.sha256
      shasum -a 256 -c checksums.sha256
    fi
  )

  # Emit machine-readable migration artifact metadata bound to exact commit and optional release version
  cat > "${OUT_DIR}/migrations-manifest.json" <<EOF
{
  "application": "NorthStarRebuilt",
  "version": "${RELEASE_VERSION:-unversioned}",
  "commit": "${COMMIT_SHA}",
  "generatedAtUtc": "$(date -u +"%Y-%m-%dT%H:%M:%SZ")",
  "count": ${#CONTEXTS[@]},
  "idempotent": true,
  "checksumFile": "checksums.sha256",
  "executionOrder": [
    "01-Logging-LoggingDbContext.sql",
    "02-Auth-AuthDbContext.sql",
    "03-Audit-AuditDbContext.sql",
    "04-Catalog-CatalogDbContext.sql",
    "05-Cart-CartDbContext.sql",
    "06-Wishlist-WishlistDbContext.sql",
    "07-Inventory-InventoryDbContext.sql",
    "08-Orders-OrdersDbContext.sql",
    "09-Payments-PaymentsDbContext.sql"
  ]
}
EOF
fi

if [[ "$MODE" == "apply" || "$MODE" == "all" ]]; then
  echo "=== Applying all 9 DbContext migrations against disposable SQL Server ==="
  for entry in "${CONTEXTS[@]}"; do
    IFS='|' read -r module ctx proj <<< "$entry"
    echo "--> [$module] Applying $ctx migrations (pass 1: fresh)..."
    dotnet ef database update \
      --context "$ctx" \
      --project "$proj" \
      --startup-project src/Host/NorthStarRebuilt \
      --configuration "$CONFIGURATION" \
      --no-build
  done

  echo "=== Verifying idempotent re-application (pass 2: already up-to-date) ==="
  for entry in "${CONTEXTS[@]}"; do
    IFS='|' read -r module ctx proj <<< "$entry"
    echo "--> [$module] Re-running $ctx database update..."
    dotnet ef database update \
      --context "$ctx" \
      --project "$proj" \
      --startup-project src/Host/NorthStarRebuilt \
      --configuration "$CONFIGURATION" \
      --no-build
  done
fi

echo "EF Core migration validation ($MODE) succeeded for all ${#CONTEXTS[@]} DbContexts."
