<#
.SYNOPSIS
    Safely backs up the local SQL Server / LocalDB database and restores it into
    the containerized SQL Server instance as the target database (default: Catalog).

.DESCRIPTION
    - Never modifies, drops, or resets the source local database (uses COPY_ONLY backup).
    - Verifies the backup file inside the SQL Server container before restoring.
    - Refuses to overwrite a non-empty target database inside the container unless -Force is supplied.
    - Re-runs docker/sqlserver/init-catalog.sql after restore so the dedicated application login
      is linked to the restored database user with db_owner permissions.

.EXAMPLE
    .\scripts\Migrate-LocalDbToDocker.ps1
    .\scripts\Migrate-LocalDbToDocker.ps1 -Force
#>
[CmdletBinding()]
param(
    [string]$SourceServer = "(localdb)\TestDB",
    [string]$SourceDatabase = "NorthStarClothingDev",
    [string]$TargetDatabase = "Catalog",
    [string]$ContainerName = "northstar-sqlserver",
    [string]$BackupDirectory = "",
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($BackupDirectory)) {
    $BackupDirectory = Join-Path $repoRoot "docker\sqlserver\backups"
}

$envFile = Join-Path $repoRoot ".env"
if (-not (Test-Path $envFile)) {
    throw "Missing .env file at '$envFile'. Copy .env.example to .env and configure credentials first."
}

function Read-DotEnv {
    param([string]$Path)
    $map = @{}
    foreach ($line in Get-Content -Path $Path) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed.StartsWith("#")) {
            continue
        }
        $idx = $trimmed.IndexOf("=")
        if ($idx -gt 0) {
            $key = $trimmed.Substring(0, $idx).Trim()
            $val = $trimmed.Substring($idx + 1).Trim().Trim('"').Trim("'")
            $map[$key] = $val
        }
    }
    return $map
}

$envVars = Read-DotEnv -Path $envFile
$saPassword = $envVars["MSSQL_SA_PASSWORD"]
$appUser = $envVars["MSSQL_APP_USER"]
$appPassword = $envVars["MSSQL_APP_PASSWORD"]

if ([string]::IsNullOrWhiteSpace($saPassword) -or [string]::IsNullOrWhiteSpace($appUser) -or [string]::IsNullOrWhiteSpace($appPassword)) {
    throw "MSSQL_SA_PASSWORD, MSSQL_APP_USER, and MSSQL_APP_PASSWORD must all be set in .env."
}

if (-not (Test-Path $BackupDirectory)) {
    New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
}

# Verify target container is running and healthy.
$containerHealth = docker inspect --format "{{.State.Health.Status}}" $ContainerName 2>$null
if ($LASTEXITCODE -ne 0 -or $containerHealth -ne "healthy") {
    throw "Container '$ContainerName' is not running and healthy (status: '$containerHealth'). Run 'docker compose up -d sqlserver' first."
}

# Check if target database already has user tables to avoid accidental overwrite.
$tableCountRaw = docker exec -e "SQLCMDPASSWORD=$saPassword" $ContainerName `
    /opt/mssql-tools18/bin/sqlcmd -S localhost,1433 -U sa -C -h -1 -W -Q `
    "SET NOCOUNT ON; IF DB_ID(N'$TargetDatabase') IS NULL SELECT 0 ELSE EXEC(N'SELECT COUNT(*) FROM [$TargetDatabase].sys.tables WHERE is_ms_shipped = 0');"

if ($LASTEXITCODE -ne 0) {
    throw "Failed to inspect target database '$TargetDatabase' in container '$ContainerName'."
}

$existingTables = [int](($tableCountRaw | Where-Object { $_ -match '^\d+$' } | Select-Object -First 1))
if ($existingTables -gt 0 -and -not $Force) {
    throw "Target database '$TargetDatabase' in '$ContainerName' already contains $existingTables user table(s). Re-run with -Force to overwrite it safely from a fresh backup."
}

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$backupFileName = "${SourceDatabase}_${timestamp}.bak"
$hostBackupPath = Join-Path $BackupDirectory $backupFileName
$containerBackupPath = "/var/opt/mssql/backup/$backupFileName"

Write-Host "[1/5] Creating COPY_ONLY backup of [$SourceDatabase] from $SourceServer..."
$backupSql = "BACKUP DATABASE [$SourceDatabase] TO DISK = N'$hostBackupPath' WITH COPY_ONLY, FORMAT, INIT, CHECKSUM, STATS = 25;"
& sqlcmd -S $SourceServer -E -b -Q $backupSql
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $hostBackupPath)) {
    throw "Failed to create local backup at '$hostBackupPath'."
}
Write-Host "      Backup created: $hostBackupPath"

Write-Host "[2/5] Verifying backup integrity inside container '$ContainerName'..."
docker exec -e "SQLCMDPASSWORD=$saPassword" $ContainerName `
    /opt/mssql-tools18/bin/sqlcmd -S localhost,1433 -U sa -C -b -Q `
    "RESTORE VERIFYONLY FROM DISK = N'$containerBackupPath' WITH CHECKSUM;"
if ($LASTEXITCODE -ne 0) {
    throw "Backup verification failed inside container."
}

Write-Host "[3/5] Inspecting logical file names in backup..."
$fileListOutput = docker exec -e "SQLCMDPASSWORD=$saPassword" $ContainerName `
    /opt/mssql-tools18/bin/sqlcmd -S localhost,1433 -U sa -C -b -h -1 -W -s "|" -Q `
    "SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'$containerBackupPath';"
if ($LASTEXITCODE -ne 0) {
    throw "Failed to read FILELISTONLY from backup."
}

$dataLogicalName = $null
$logLogicalName = $null
foreach ($row in $fileListOutput) {
    $parts = $row -split '\|'
    if ($parts.Length -ge 3) {
        if ($parts[2].Trim() -eq "D" -and -not $dataLogicalName) {
            $dataLogicalName = $parts[0].Trim()
        } elseif ($parts[2].Trim() -eq "L" -and -not $logLogicalName) {
            $logLogicalName = $parts[0].Trim()
        }
    }
}

if ([string]::IsNullOrWhiteSpace($dataLogicalName) -or [string]::IsNullOrWhiteSpace($logLogicalName)) {
    throw "Could not determine logical DATA and LOG file names from backup."
}
Write-Host "      Logical files: DATA='$dataLogicalName', LOG='$logLogicalName'"

Write-Host "[4/5] Restoring backup into [$TargetDatabase] inside '$ContainerName'..."
$restoreSql = @"
IF DB_ID(N'$TargetDatabase') IS NOT NULL
BEGIN
    ALTER DATABASE [$TargetDatabase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
END;
RESTORE DATABASE [$TargetDatabase]
FROM DISK = N'$containerBackupPath'
WITH
    MOVE N'$dataLogicalName' TO N'/var/opt/mssql/data/${TargetDatabase}.mdf',
    MOVE N'$logLogicalName' TO N'/var/opt/mssql/data/${TargetDatabase}_log.ldf',
    REPLACE,
    RECOVERY,
    STATS = 25;
ALTER DATABASE [$TargetDatabase] SET MULTI_USER;
"@

docker exec -e "SQLCMDPASSWORD=$saPassword" $ContainerName `
    /opt/mssql-tools18/bin/sqlcmd -S localhost,1433 -U sa -C -b -Q $restoreSql
if ($LASTEXITCODE -ne 0) {
    throw "Database restore failed."
}

Write-Host "[5/5] Re-applying idempotent login & permissions script for [$TargetDatabase]..."
$initScriptPath = Join-Path $repoRoot "docker\sqlserver\init-catalog.sql"
Get-Content -Raw -Path $initScriptPath | docker exec -i `
    -e "SQLCMDPASSWORD=$saPassword" `
    -e "DB_NAME=$TargetDatabase" `
    -e "APP_USER=$appUser" `
    -e "APP_PASSWORD=$appPassword" `
    $ContainerName `
    /opt/mssql-tools18/bin/sqlcmd -S localhost,1433 -U sa -C -b
if ($LASTEXITCODE -ne 0) {
    throw "Failed to apply login and permissions script after restore."
}

Write-Host "Migration complete: [$SourceDatabase] -> [$TargetDatabase] in container '$ContainerName'."
