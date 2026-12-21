<#
.SYNOPSIS
    Local Windows CI verification script for NorthStarRebuilt.
.DESCRIPTION
    Mirrors the GitHub Actions CI workflow locally:
      - Verifies pinned .NET SDK from global.json
      - Restores dependencies in --locked-mode (enforcing NuGetAudit)
      - Builds the full solution in Release mode
      - Runs fast unit/search-eval tests and security regression tests with TRX + Cobertura coverage
      - Optionally runs SQL Server integration tests and EF Core migration drift checks
.EXAMPLE
    ./scripts/ci/verify-local.ps1
    ./scripts/ci/verify-local.ps1 -IncludeEfDriftCheck
    ./scripts/ci/verify-local.ps1 -IncludeIntegration
#>
[CmdletBinding()]
param(
    [switch]$IncludeIntegration,
    [switch]$IncludeEfDriftCheck,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

function Invoke-Checked {
    param([string]$Label, [scriptblock]$Action)
    Write-Host "`n=== $Label ===" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $Action
    $code = $LASTEXITCODE
    $sw.Stop()
    if ($code -ne 0) {
        throw "$Label failed with exit code $code after $([math]::Round($sw.Elapsed.TotalSeconds, 2))s."
    }
    Write-Host "OK: $Label ($([math]::Round($sw.Elapsed.TotalSeconds, 2))s)" -ForegroundColor Green
}

Write-Host "Active .NET SDK: $(dotnet --version)"

Invoke-Checked "Locked NuGet restore & audit" {
    dotnet restore NorthStarRebuilt.slnx --locked-mode
}

Invoke-Checked "Release build" {
    dotnet build NorthStarRebuilt.slnx -c $Configuration --no-restore
}

$fastProjects = @(
    "tests/Cart/NorthStar.Domain.Cart.Tests/NorthStar.Domain.Cart.Tests.csproj",
    "tests/Inventory/NorthStar.Domain.Inventory.Tests/NorthStar.Domain.Inventory.Tests.csproj",
    "tests/Orders/NorthStar.Domain.Orders.Tests/NorthStar.Domain.Orders.Tests.csproj",
    "tests/Payments/NorthStar.Domain.Payments.Tests/NorthStar.Domain.Payments.Tests.csproj",
    "tests/Catalog/NorthStar.Domain.Products.Tests/NorthStar.Domain.Products.Tests.csproj",
    "tests/Wishlist/NorthStar.Domain.Wishlist.Tests/NorthStar.Domain.Wishlist.Tests.csproj",
    "tests/Auth/NorthStar.Application.Auth.Tests/NorthStar.Application.Auth.Tests.csproj",
    "tests/Cart/NorthStar.Application.Cart.Tests/NorthStar.Application.Cart.Tests.csproj",
    "tests/Catalog/NorthStar.Application.Catalog.Tests/NorthStar.Application.Catalog.Tests.csproj",
    "tests/Inventory/NorthStar.Application.Inventory.Tests/NorthStar.Application.Inventory.Tests.csproj",
    "tests/Orders/NorthStar.Application.Orders.Tests/NorthStar.Application.Orders.Tests.csproj",
    "tests/Payments/NorthStar.Application.Payments.Tests/NorthStar.Application.Payments.Tests.csproj",
    "tests/Wishlist/NorthStar.Application.Wishlist.Tests/NorthStar.Application.Wishlist.Tests.csproj"
)

Invoke-Checked "Fast unit tests (13 projects)" {
    foreach ($proj in $fastProjects) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($proj)
        dotnet test $proj -c $Configuration --no-build --verbosity minimal `
            --results-directory "TestResults/local/fast/$name" `
            --logger "trx;LogFileName=$name.trx" `
            --collect:"XPlat Code Coverage" `
            -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=cobertura `
               DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByFile="**/Migrations/**/*.cs,**/obj/**/*.cs"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    dotnet test tests/Catalog/NorthStar.Infrastructure.Catalog.Tests/NorthStar.Infrastructure.Catalog.Tests.csproj `
        -c $Configuration --no-build --verbosity minimal `
        --filter "Category!=LiveIntegration&FullyQualifiedName!~MigrationTests" `
        --results-directory "TestResults/local/fast/NorthStar.Infrastructure.Catalog.Tests" `
        --logger "trx;LogFileName=NorthStar.Infrastructure.Catalog.Tests.trx" `
        --collect:"XPlat Code Coverage" `
        -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=cobertura `
           DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByFile="**/Migrations/**/*.cs,**/obj/**/*.cs"
}

Invoke-Checked "Application security regression tests" {
    dotnet test tests/Security/NorthStar.Security.Tests/NorthStar.Security.Tests.csproj `
        -c $Configuration --no-build --verbosity minimal `
        --results-directory "TestResults/local/security" `
        --logger "trx;LogFileName=NorthStar.Security.Tests.trx" `
        --collect:"XPlat Code Coverage" `
        -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=cobertura `
           DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByFile="**/Migrations/**/*.cs,**/obj/**/*.cs"
}

if ($IncludeEfDriftCheck) {
    Invoke-Checked "EF Core pending model changes check (9 DbContexts)" {
        dotnet tool restore
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $prevConn = $env:ConnectionStrings__Catalog
        if ([string]::IsNullOrWhiteSpace($prevConn)) {
            $env:ConnectionStrings__Catalog = "Server=127.0.0.1,1433;Database=NorthStarDesignTime;User Id=sa;Password=DesignTimeOnly!123;Encrypt=True;TrustServerCertificate=True"
        }
        try {
            $contexts = @(
                @("LoggingDbContext", "src/Host/NorthStarRebuilt"),
                @("AuthDbContext", "src/Auth/NorthStar.Infrastructure.Auth"),
                @("AuditDbContext", "src/Admin/NorthStar.Infrastructure.Admin"),
                @("CatalogDbContext", "src/Catalog/NorthStar.Infrastructure.Catalog"),
                @("CartDbContext", "src/Cart/NorthStar.Infrastructure.Cart"),
                @("WishlistDbContext", "src/Wishlist/NorthStar.Infrastructure.Wishlist"),
                @("InventoryDbContext", "src/Inventory/NorthStar.Infrastructure.Inventory"),
                @("OrdersDbContext", "src/Orders/NorthStar.Infrastructure.Orders"),
                @("PaymentsDbContext", "src/Payments/NorthStar.Infrastructure.Payments")
            )
            foreach ($pair in $contexts) {
                Write-Host "Checking $($pair[0]) ($($pair[1]))..."
                dotnet ef migrations has-pending-model-changes `
                    --context $pair[0] --project $pair[1] `
                    --startup-project src/Host/NorthStarRebuilt `
                    --configuration $Configuration --no-build
                if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            }
        }
        finally {
            $env:ConnectionStrings__Catalog = $prevConn
        }
    }
}

if ($IncludeIntegration) {
    Invoke-Checked "SQL Server & Redis integration tests" {
        $integrationProjects = @(
            @("tests/Admin/NorthStar.Admin.Tests/NorthStar.Admin.Tests.csproj", ""),
            @("tests/Catalog/NorthStar.Api.Catalog.Tests/NorthStar.Api.Catalog.Tests.csproj", ""),
            @("tests/Auth/NorthStar.Infrastructure.Auth.Tests/NorthStar.Infrastructure.Auth.Tests.csproj", ""),
            @("tests/Shared/NorthStar.Infrastructure.Caching.Tests/NorthStar.Infrastructure.Caching.Tests.csproj", ""),
            @("tests/Catalog/NorthStar.Infrastructure.Catalog.Tests/NorthStar.Infrastructure.Catalog.Tests.csproj", "FullyQualifiedName~MigrationTests"),
            @("tests/Cart/NorthStar.Integration.Cart.Tests/NorthStar.Integration.Cart.Tests.csproj", ""),
            @("tests/Inventory/NorthStar.Integration.Inventory.Tests/NorthStar.Integration.Inventory.Tests.csproj", ""),
            @("tests/Orders/NorthStar.Integration.Orders.Tests/NorthStar.Integration.Orders.Tests.csproj", ""),
            @("tests/Payments/NorthStar.Integration.Payments.Tests/NorthStar.Integration.Payments.Tests.csproj", "Category!=LiveIntegration"),
            @("tests/Wishlist/NorthStar.Integration.Wishlist.Tests/NorthStar.Integration.Wishlist.Tests.csproj", ""),
            @("tests/Catalog/NorthStar.Persistence.Catalog.Tests/NorthStar.Persistence.Catalog.Tests.csproj", "")
        )
        foreach ($item in $integrationProjects) {
            $proj = $item[0]; $filter = $item[1]
            $name = [System.IO.Path]::GetFileNameWithoutExtension($proj)
            $args = @("test", $proj, "-c", $Configuration, "--no-build", "--verbosity", "minimal",
                      "--results-directory", "TestResults/local/integration/$name",
                      "--logger", "trx;LogFileName=$name.trx")
            if ($filter) { $args += @("--filter", $filter) }
            & dotnet @args
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
    }
}

Write-Host "`nAll selected local CI verification checks PASSED." -ForegroundColor Green
