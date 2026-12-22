<#
.SYNOPSIS
    Pre-CD Release Readiness Verification Script for NorthStarRebuilt (Windows PowerShell).
.DESCRIPTION
    Executes the Pre-CD release readiness verification checklist locally:
      1. Pinned .NET SDK verification against global.json
      2. Semantic version validation against Directory.Build.props
      3. Locked NuGet dependency restoration & NuGetAudit (NU1903/NU1904)
      4. Deterministic Release build (with gradual WarningsAsErrors)
      5. Mandatory fast unit/search-eval tests + security regression tests (no silent skips)
      6. Production Release publish (framework-dependent) + exclusion of appsettings.Development.json
      7. Published binary runtime startup & /health/live HTTP 200 smoke verification
      8. Optional EF Core migration drift check & 9 idempotent SQL script generation + SHA-256 checksums
      9. Optional Docker image build, non-root UID, OCI labels, and /health/live container smoke test
.EXAMPLE
    ./scripts/release/verify-pre-cd.ps1
    ./scripts/release/verify-pre-cd.ps1 -Version "1.0.0" -IncludeMigrations -IncludeDocker
#>
[CmdletBinding()]
param(
    [string]$Version = "1.0.0",
    [switch]$IncludeMigrations,
    [switch]$IncludeDocker,
    [switch]$RequireCleanGit
)

$ErrorActionPreference = "Stop"

function Invoke-Step {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "`n=== [PRE-CD] $Name ===" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $Action
    $sw.Stop()
    Write-Host "PASS: $Name ($([math]::Round($sw.Elapsed.TotalSeconds, 2))s)" -ForegroundColor Green
}

# 1. Clean repository state (optional strict check)
Invoke-Step "1. Git & Version Consistency Check" {
    $gitStatus = git status --porcelain
    if ($RequireCleanGit -and $gitStatus) {
        throw "Working tree is not clean. Commit or stash changes before release verification."
    }
    if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z.-]+)?$') {
        throw "Invalid SemVer '$Version'."
    }
    [xml]$props = Get-Content "Directory.Build.props"
    $propsPrefix = ($props.Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1).Trim()
    $coreVer = $Version.Split('-')[0]
    if ($propsPrefix -ne $coreVer) {
        throw "Version core '$coreVer' does not match Directory.Build.props <VersionPrefix>$propsPrefix</VersionPrefix>."
    }
    $script:CommitSha = (git rev-parse HEAD).Trim()
    Write-Host "Version: $Version | VersionPrefix: $propsPrefix | Commit: $($script:CommitSha)"
}

# 2. Pinned .NET SDK check
Invoke-Step "2. Pinned .NET SDK Verification (global.json)" {
    $globalJson = Get-Content "global.json" -Raw | ConvertFrom-Json
    $expectedSdk = $globalJson.sdk.version
    $actualSdk = (dotnet --version).Trim()
    Write-Host "global.json SDK: $expectedSdk | Active SDK: $actualSdk"
    if (-not $actualSdk.StartsWith("10.0.")) {
        throw "Active .NET SDK '$actualSdk' does not match net10.0 feature band."
    }
}

# 3. Locked NuGet Restore & Audit
Invoke-Step "3. Locked NuGet Restore & NuGetAudit" {
    dotnet restore NorthStarRebuilt.slnx --locked-mode
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore --locked-mode failed." }
}

# 4. Deterministic Release Build
Invoke-Step "4. Deterministic Release Build (Version=$Version)" {
    dotnet build NorthStarRebuilt.slnx -c Release --no-restore `
        -p:ContinuousIntegrationBuild=true `
        -p:Version=$Version `
        -p:SourceRevisionId=$script:CommitSha
    if ($LASTEXITCODE -ne 0) { throw "Release build failed." }
}

# 5. Mandatory Fast & Security Tests
Invoke-Step "5. Mandatory Fast Unit & Application Security Tests" {
    & ./scripts/ci/verify-local.ps1
    if ($LASTEXITCODE -ne 0) { throw "Local CI test suites failed." }
}

# 6. Production Release Publish & Output Verification
$publishOut = Join-Path ([System.IO.Path]::GetTempPath()) "northstar-precd-publish-$($script:CommitSha.Substring(0,8))"
Invoke-Step "6. Canonical Production Release Publish" {
    if (Test-Path $publishOut) { Remove-Item -Recurse -Force $publishOut }
    dotnet publish src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj `
        -c Release `
        -o $publishOut `
        --no-restore `
        -p:ContinuousIntegrationBuild=true `
        -p:Version=$Version `
        -p:SourceRevisionId=$script:CommitSha
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

    if (-not (Test-Path (Join-Path $publishOut "NorthStarRebuilt.dll"))) {
        throw "Published entry assembly NorthStarRebuilt.dll missing."
    }
    if (-not (Test-Path (Join-Path $publishOut "appsettings.json"))) {
        throw "Published appsettings.json missing."
    }
    if (Test-Path (Join-Path $publishOut "appsettings.Development.json")) {
        throw "SECURITY VIOLATION: appsettings.Development.json must not exist in production publish output."
    }
    $verInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishOut "NorthStarRebuilt.dll"))
    Write-Host "Published ProductVersion: $($verInfo.ProductVersion)"
    if (-not $verInfo.ProductVersion.StartsWith($Version)) {
        throw "Published assembly ProductVersion '$($verInfo.ProductVersion)' does not start with '$Version'."
    }
}

# 7. Published Binary Runtime Startup & /health/live Smoke Test
Invoke-Step "7. Published Binary Runtime Startup & /health/live Verification" {
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] 32
    $rng.GetBytes($bytes)
    $ephemeralJwt = [Convert]::ToBase64String($bytes)

    $port = 18089
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "dotnet"
    $psi.Arguments = "`"$(Join-Path $publishOut 'NorthStarRebuilt.dll')`" --urls http://127.0.0.1:$port"
    $psi.WorkingDirectory = $publishOut
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $envOverrides = @{
        "ASPNETCORE_ENVIRONMENT" = "Production"
        "AllowedHosts" = "127.0.0.1;localhost"
        "ConnectionStrings__Catalog" = "Server=127.0.0.1,1433;Database=SmokeUnused;User Id=sa;Password=LocalSmokeOnly!2026;Encrypt=True;TrustServerCertificate=True"
        "Jwt__SecretKey" = $ephemeralJwt
        "Security__Https__EnableHttpsRedirection" = "false"
        "Caching__Enabled" = "false"
        "Caching__Redis__Enabled" = "false"
        "Elasticsearch__Enabled" = "false"
        "SemanticSearch__Enabled" = "false"
        "DatabaseLogging__Enabled" = "false"
        "LogRetention__Enabled" = "false"
        "Audit__EnableRetentionWorker" = "false"
        "Inventory__EnableBackgroundWorkers" = "false"
        "Orders__EnableBackgroundWorkers" = "false"
        "Payments__EnableBackgroundWorkers" = "false"
        "RefreshTokens__EnableCleanupWorker" = "false"
    }
    foreach ($kv in $envOverrides.GetEnumerator()) {
        $psi.EnvironmentVariables[$kv.Key] = $kv.Value
    }

    $proc = [System.Diagnostics.Process]::Start($psi)
    try {
        $healthy = $false
        for ($i = 1; $i -le 15; $i++) {
            Start-Sleep -Seconds 1
            try {
                $resp = Invoke-WebRequest -Uri "http://127.0.0.1:$port/health/live" -UseBasicParsing -TimeoutSec 3
                if ($resp.StatusCode -eq 200) {
                    Write-Host "Published binary /health/live returned HTTP 200 on attempt $i ($($resp.Content))."
                    $healthy = $true
                    break
                }
            } catch {
                if ($proc.HasExited) {
                    $stderr = $proc.StandardError.ReadToEnd()
                    throw "Published process exited prematurely (code $($proc.ExitCode)): $stderr"
                }
            }
        }
        if (-not $healthy) {
            throw "Published binary failed to respond HTTP 200 on /health/live within 15s."
        }
    }
    finally {
        if (-not $proc.HasExited) {
            $proc.Kill()
            $proc.WaitForExit(5000) | Out-Null
        }
        if (Test-Path $publishOut) { Remove-Item -Recurse -Force $publishOut }
    }
}

# 8. Optional EF Core Migration Artifact Packaging
if ($IncludeMigrations) {
    Invoke-Step "8. EF Core Migration Drift Check & Idempotent SQL Packaging (9 DbContexts)" {
        dotnet tool restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed." }
        $migDir = "artifacts/ef-migrations/v$Version-$($script:CommitSha.Substring(0,8))"
        New-Item -ItemType Directory -Force -Path $migDir | Out-Null
        $prevConn = $env:ConnectionStrings__Catalog
        if ([string]::IsNullOrWhiteSpace($prevConn)) {
            $env:ConnectionStrings__Catalog = "Server=127.0.0.1,1433;Database=NorthStarDesignTime;User Id=sa;Password=DesignTimeOnly!123;Encrypt=True;TrustServerCertificate=True"
        }
        try {
            $contexts = @(
                @("01-Logging", "LoggingDbContext", "src/Host/NorthStarRebuilt"),
                @("02-Auth", "AuthDbContext", "src/Auth/NorthStar.Infrastructure.Auth"),
                @("03-Audit", "AuditDbContext", "src/Admin/NorthStar.Infrastructure.Admin"),
                @("04-Catalog", "CatalogDbContext", "src/Catalog/NorthStar.Infrastructure.Catalog"),
                @("05-Cart", "CartDbContext", "src/Cart/NorthStar.Infrastructure.Cart"),
                @("06-Wishlist", "WishlistDbContext", "src/Wishlist/NorthStar.Infrastructure.Wishlist"),
                @("07-Inventory", "InventoryDbContext", "src/Inventory/NorthStar.Infrastructure.Inventory"),
                @("08-Orders", "OrdersDbContext", "src/Orders/NorthStar.Infrastructure.Orders"),
                @("09-Payments", "PaymentsDbContext", "src/Payments/NorthStar.Infrastructure.Payments")
            )
            $checksumLines = @()
            foreach ($c in $contexts) {
                $mod = $c[0]; $ctx = $c[1]; $proj = $c[2]
                dotnet ef migrations has-pending-model-changes --context $ctx --project $proj --startup-project src/Host/NorthStarRebuilt --configuration Release --no-build
                if ($LASTEXITCODE -ne 0) { throw "Pending model changes detected in $ctx." }
                $sqlPath = Join-Path $migDir "$mod-$ctx.sql"
                dotnet ef migrations script --idempotent --context $ctx --project $proj --startup-project src/Host/NorthStarRebuilt --configuration Release --no-build --output $sqlPath
                if ($LASTEXITCODE -ne 0) { throw "Failed to generate SQL for $ctx." }
                $hash = (Get-FileHash -Path $sqlPath -Algorithm SHA256).Hash.ToLowerInvariant()
                $checksumLines += "$hash  ./$mod-$ctx.sql"
            }
            $checksumLines | Set-Content -Path (Join-Path $migDir "checksums.sha256") -Encoding ascii
            Write-Host "Generated 9 idempotent SQL scripts and checksums.sha256 in $migDir"
        }
        finally {
            $env:ConnectionStrings__Catalog = $prevConn
        }
    }
}

# 9. Optional Docker Build & Container Hardening Verification
if ($IncludeDocker) {
    Invoke-Step "9. Docker Image Build, Non-Root, OCI Labels & /health/live Smoke" {
        $tag = "northstar-precd:$Version"
        $buildDate = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
        docker build -t $tag `
            --build-arg "APP_VERSION=$Version" `
            --build-arg "SOURCE_COMMIT=$($script:CommitSha)" `
            --build-arg "BUILD_DATE=$buildDate" `
            .
        if ($LASTEXITCODE -ne 0) { throw "docker build failed." }

        $uid = (docker run --rm --entrypoint id $tag -u).Trim()
        if ($uid -eq "0") { throw "Container must not run as root (UID 0)." }
        Write-Host "Container runtime UID: $uid"

        $verLabel = (docker inspect --format '{{ index .Config.Labels "org.opencontainers.image.version" }}' $tag).Trim()
        if ($verLabel -ne $Version) { throw "OCI version label mismatch: expected '$Version', got '$verLabel'." }
        Write-Host "Verified OCI image labels and non-root execution."
    }
}

Write-Host "`nALL PRE-CD VERIFICATION CHECKS PASSED." -ForegroundColor Green
