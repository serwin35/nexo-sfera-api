<#
.SYNOPSIS
    Builds a checkout of the bridge and swaps it into the running NSSM service, with a health check and rollback.

.DESCRIPTION
    Called by .github/workflows/deploy-bridge.yml on the Nexo server's self-hosted runner (or by hand there):
      1. builds SourceDir with its own scripts\build-release.ps1 into a staging folder (SDK DLLs from NEXO_SDK_DIR);
      2. runs the tests (unless -SkipTests); nothing is touched if the build or a test fails;
      3. copies the running folder to a backup, stops the service, copies the new files over it
         (the running folder's appsettings*.json are never replaced) and starts the service;
      4. waits for GET /api/health = Healthy and checks that the exe is the new build;
         otherwise restores the backup and starts the previous version.
    The last KeepBackups backups stay next to the service folder (<folder>-backups).

.EXAMPLE
    .\scripts\deploy\deploy.ps1 -SourceDir C:\src\nexo-sfera-api
#>
param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [string]$ServiceName = '',
    [string]$NexoSdkDir = $env:NEXO_SDK_DIR,
    [string]$BackupRoot = $env:NEXO_BRIDGE_BACKUPS,
    [int]$KeepBackups = 3,
    [string]$HealthUrl = 'http://localhost:5000/api/health',
    [int]$HealthTimeoutSec = 180,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BridgeService.ps1')

$SourceDir = (Resolve-Path $SourceDir).Path
$commit = (& git -C $SourceDir rev-parse HEAD).Trim()
$short = $commit.Substring(0, 7)
$service = Find-BridgeService -Name $ServiceName
$appDir = $service.Directory
Write-Host "Deploying $commit to service '$($service.Name)' in $appDir"

# 1. SDK DLLs for the build (never in git).
$sdkTarget = Join-Path $SourceDir 'src\lib\nexo-sdk'
if (-not (Test-Path (Join-Path $sdkTarget 'InsERT.Moria.Sfera.dll'))) {
    if (-not $NexoSdkDir -or -not (Test-Path (Join-Path $NexoSdkDir 'InsERT.Moria.Sfera.dll'))) {
        throw 'Nexo SDK DLLs not found: set NEXO_SDK_DIR (install-runner.ps1 does) or pass -NexoSdkDir'
    }
    New-Item -ItemType Directory -Path $sdkTarget -Force | Out-Null
    Copy-Item (Join-Path $NexoSdkDir '*.dll') $sdkTarget -Force
}

# 2. Build into a staging folder.
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$staging = Join-Path $tempRoot "nexo-bridge-deploy-$short"
& (Join-Path $SourceDir 'scripts\build-release.ps1') -OutputDir $staging -NoZip -Version $short
if ($LASTEXITCODE) { throw "build-release.ps1 failed ($LASTEXITCODE); nothing deployed" }
$newExe = Join-Path $staging 'NexoSferaApi.exe'
if (-not (Test-Path $newExe)) { throw 'The build produced no NexoSferaApi.exe; nothing deployed' }

# 3. Tests against the build.
if (-not $SkipTests) {
    $env:NEXO_PUBLISH_DIR = $staging
    & dotnet test (Join-Path $SourceDir 'tests\NexoSferaApi.Tests\NexoSferaApi.Tests.csproj') --configuration Release --nologo
    if ($LASTEXITCODE) { throw "Tests failed ($LASTEXITCODE); nothing deployed" }
}

# 4. The running folder keeps its own configuration.
Get-ChildItem $staging -Filter 'appsettings*.json' | Remove-Item -Force

# 5. Backup of the running files.
if (-not $BackupRoot) { $BackupRoot = "$appDir-backups" }
New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null
$backup = Join-Path $BackupRoot ('{0}-before-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $short)
Invoke-Robocopy $appDir $backup
Write-Host "Backup of the running files: $backup"

# 6. Swap, check, roll back on failure.
$replaced = $false
try {
    Stop-Service -Name $service.Name -ErrorAction Stop
    Wait-FileUnlocked $service.Application 60
    $replaced = $true
    Invoke-Robocopy $staging $appDir @('/XF', 'appsettings*.json')
    Start-Service -Name $service.Name
    if (-not (Wait-BridgeHealthy $HealthUrl $HealthTimeoutSec)) { throw 'the new version did not become Healthy' }
    if ((Get-FileHash $service.Application).Hash -ne (Get-FileHash $newExe).Hash) { throw 'the running exe is not the new build' }
} catch {
    $reason = $_.Exception.Message
    if ($replaced) {
        Write-Host "Rolling back to $backup ($reason)"
        Stop-Service -Name $service.Name -ErrorAction SilentlyContinue
        Wait-FileUnlocked $service.Application 60
        Invoke-Robocopy $backup $appDir
        Start-Service -Name $service.Name
        $healthy = Wait-BridgeHealthy $HealthUrl $HealthTimeoutSec
        throw "Deploy of $short failed: $reason. The previous files are back (Healthy: $healthy)."
    }

    Start-Service -Name $service.Name -ErrorAction SilentlyContinue
    throw "Deploy of $short failed before any file was replaced: $reason"
}

# 7. Keep the newest backups, drop the staging folder.
Get-ChildItem $BackupRoot -Directory | Sort-Object Name -Descending | Select-Object -Skip $KeepBackups |
    Remove-Item -Recurse -Force
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Deployed $commit to '$($service.Name)'. Previous files: $backup"
