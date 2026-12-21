#!/usr/bin/env bash
# Enterprise CI test runner for NorthStarRebuilt.
# Runs non-overlapping test suites with unique TRX outputs and Cobertura coverage.
set -euo pipefail

SUITE="${1:-}"
RESULTS_DIR="${2:-TestResults/${SUITE}}"
CONFIGURATION="${CONFIGURATION:-Release}"
COLLECT_COVERAGE="${COLLECT_COVERAGE:-true}"

if [[ -z "$SUITE" ]]; then
  echo "Usage: $0 <fast|security|integration|live-stripe|live-gemini> [results-dir]" >&2
  exit 2
fi

mkdir -p "$RESULTS_DIR"

declare -a ENTRIES=()

case "$SUITE" in
  fast)
    # 13 pure Domain + Application unit suites + deterministic in-memory Catalog search/eval tests
    ENTRIES=(
      "tests/Cart/NorthStar.Domain.Cart.Tests/NorthStar.Domain.Cart.Tests.csproj|"
      "tests/Inventory/NorthStar.Domain.Inventory.Tests/NorthStar.Domain.Inventory.Tests.csproj|"
      "tests/Orders/NorthStar.Domain.Orders.Tests/NorthStar.Domain.Orders.Tests.csproj|"
      "tests/Payments/NorthStar.Domain.Payments.Tests/NorthStar.Domain.Payments.Tests.csproj|"
      "tests/Catalog/NorthStar.Domain.Products.Tests/NorthStar.Domain.Products.Tests.csproj|"
      "tests/Wishlist/NorthStar.Domain.Wishlist.Tests/NorthStar.Domain.Wishlist.Tests.csproj|"
      "tests/Auth/NorthStar.Application.Auth.Tests/NorthStar.Application.Auth.Tests.csproj|"
      "tests/Cart/NorthStar.Application.Cart.Tests/NorthStar.Application.Cart.Tests.csproj|"
      "tests/Catalog/NorthStar.Application.Catalog.Tests/NorthStar.Application.Catalog.Tests.csproj|"
      "tests/Inventory/NorthStar.Application.Inventory.Tests/NorthStar.Application.Inventory.Tests.csproj|"
      "tests/Orders/NorthStar.Application.Orders.Tests/NorthStar.Application.Orders.Tests.csproj|"
      "tests/Payments/NorthStar.Application.Payments.Tests/NorthStar.Application.Payments.Tests.csproj|"
      "tests/Wishlist/NorthStar.Application.Wishlist.Tests/NorthStar.Application.Wishlist.Tests.csproj|"
      "tests/Catalog/NorthStar.Infrastructure.Catalog.Tests/NorthStar.Infrastructure.Catalog.Tests.csproj|Category!=LiveIntegration&FullyQualifiedName!~MigrationTests"
    )
    ;;

  security)
    ENTRIES=(
      "tests/Security/NorthStar.Security.Tests/NorthStar.Security.Tests.csproj|"
    )
    ;;

  integration)
    if [[ -z "${NORTHSTAR_TEST_SQLSERVER:-}" ]]; then
      echo "ERROR: NORTHSTAR_TEST_SQLSERVER must be set for the mandatory integration test suite." >&2
      exit 1
    fi
    export NORTHSTAR_REQUIRE_SQLSERVER="true"

    # All 11 SQL Server / Testcontainers Redis suites (zero overlap with fast or live tests)
    ENTRIES=(
      "tests/Admin/NorthStar.Admin.Tests/NorthStar.Admin.Tests.csproj|"
      "tests/Catalog/NorthStar.Api.Catalog.Tests/NorthStar.Api.Catalog.Tests.csproj|"
      "tests/Auth/NorthStar.Infrastructure.Auth.Tests/NorthStar.Infrastructure.Auth.Tests.csproj|"
      "tests/Shared/NorthStar.Infrastructure.Caching.Tests/NorthStar.Infrastructure.Caching.Tests.csproj|"
      "tests/Catalog/NorthStar.Infrastructure.Catalog.Tests/NorthStar.Infrastructure.Catalog.Tests.csproj|FullyQualifiedName~MigrationTests"
      "tests/Cart/NorthStar.Integration.Cart.Tests/NorthStar.Integration.Cart.Tests.csproj|"
      "tests/Inventory/NorthStar.Integration.Inventory.Tests/NorthStar.Integration.Inventory.Tests.csproj|"
      "tests/Orders/NorthStar.Integration.Orders.Tests/NorthStar.Integration.Orders.Tests.csproj|"
      "tests/Payments/NorthStar.Integration.Payments.Tests/NorthStar.Integration.Payments.Tests.csproj|Category!=LiveIntegration"
      "tests/Wishlist/NorthStar.Integration.Wishlist.Tests/NorthStar.Integration.Wishlist.Tests.csproj|"
      "tests/Catalog/NorthStar.Persistence.Catalog.Tests/NorthStar.Persistence.Catalog.Tests.csproj|"
    )
    ;;

  live-stripe)
    if [[ -z "${NORTHSTAR_STRIPE_TEST_API_KEY:-}" ]]; then
      echo "ERROR: NORTHSTAR_STRIPE_TEST_API_KEY (rk_test_* or sk_test_*) is required for live-stripe." >&2
      exit 1
    fi
    if [[ ! "${NORTHSTAR_STRIPE_TEST_API_KEY}" =~ ^(rk_test_|sk_test_) ]]; then
      echo "ERROR: Refusing to run live Stripe tests with a non-test key." >&2
      exit 1
    fi
    COLLECT_COVERAGE="false"
    ENTRIES=(
      "tests/Payments/NorthStar.Integration.Payments.Tests/NorthStar.Integration.Payments.Tests.csproj|Category=LiveIntegration"
    )
    ;;

  live-gemini)
    if [[ "${NORTHSTAR_RUN_LIVE_GEMINI_TESTS:-}" != "true" ]]; then
      echo "ERROR: NORTHSTAR_RUN_LIVE_GEMINI_TESTS=true is required for live-gemini." >&2
      exit 1
    fi
    COLLECT_COVERAGE="false"
    ENTRIES=(
      "tests/Catalog/NorthStar.Infrastructure.Catalog.Tests/NorthStar.Infrastructure.Catalog.Tests.csproj|Category=LiveIntegration"
    )
    ;;

  *)
    echo "ERROR: Unknown test suite '$SUITE'." >&2
    exit 2
    ;;
esac

FAILED_PROJECTS=()

for entry in "${ENTRIES[@]}"; do
  IFS='|' read -r proj filter <<< "$entry"
  proj_name="$(basename "$proj" .csproj)"
  proj_out_dir="${RESULTS_DIR}/${proj_name}"
  mkdir -p "$proj_out_dir"

  echo "================================================================"
  echo "Running [$SUITE] -> $proj_name"
  echo "================================================================"

  args=(
    test "$proj"
    -c "$CONFIGURATION"
    --no-build
    --verbosity minimal
    --results-directory "$proj_out_dir"
    --logger "trx;LogFileName=${proj_name}.trx"
  )

  if [[ -n "$filter" ]]; then
    args+=(--filter "$filter")
  fi

  if [[ "$COLLECT_COVERAGE" == "true" ]]; then
    args+=(
      --collect:"XPlat Code Coverage"
      --
      DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=cobertura
      DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Exclude="[*.Tests]*,[xunit.*]*"
      DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByFile="**/Migrations/**/*.cs,**/obj/**/*.cs"
      DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByAttribute="Obsolete,GeneratedCodeAttribute,CompilerGeneratedAttribute,ExcludeFromCodeCoverageAttribute"
      DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.SkipAutoProps=true
    )
  fi

  if ! dotnet "${args[@]}"; then
    echo "FAILED: $proj_name" >&2
    FAILED_PROJECTS+=("$proj_name")
  fi
done

if (( ${#FAILED_PROJECTS[@]} > 0 )); then
  echo "" >&2
  echo "Test suite '$SUITE' failed in ${#FAILED_PROJECTS[@]} project(s): ${FAILED_PROJECTS[*]}" >&2
  exit 1
fi

echo "Test suite '$SUITE' completed successfully (${#ENTRIES[@]} project(s))."
