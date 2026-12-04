# Shared helpers for deploy.ps1 and install-runner.ps1 (Windows PowerShell 5.1 compatible).

function Find-BridgeService {
    <# The NSSM service whose Application is NexoSferaApi.exe: name, exe path and folder. #>
    param([string]$Name = '')

    $found = @()
    foreach ($key in Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services' -ErrorAction SilentlyContinue) {
        if ($Name -and $key.PSChildName -ne $Name) { continue }
        $parameters = Join-Path $key.PSPath 'Parameters'
        if (-not (Test-Path $parameters)) { continue }
        $application = (Get-ItemProperty -Path $parameters -Name Application -ErrorAction SilentlyContinue).Application
        if ($application -and ((Split-Path $application -Leaf) -ieq 'NexoSferaApi.exe')) {
            $found += [pscustomobject]@{
                Name        = $key.PSChildName
                Application = $application
                Directory   = (Split-Path $application -Parent)
            }
        }
    }

    if ($found.Count -ne 1) {
        $named = if ($Name) { " named '$Name'" } else { '' }
        throw "Expected one NSSM service running NexoSferaApi.exe$named, found $($found.Count). Pass -ServiceName."
    }

    return $found[0]
}

function Invoke-Robocopy {
    <# Copies a folder tree; robocopy exit codes below 8 mean success. #>
    param([string]$From, [string]$To, [string[]]$Extra = @())

    & robocopy $From $To /E /R:2 /W:2 /NFL /NDL /NJH /NJS /NP @Extra | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy $From -> $To failed ($LASTEXITCODE)"
    }
    $global:LASTEXITCODE = 0
}

function Wait-FileUnlocked {
    <# Waits until a file (the service exe) can be opened exclusively, i.e. the process has exited. #>
    param([string]$Path, [int]$TimeoutSec = 60)

    if (-not (Test-Path $Path)) { return }
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ($true) {
        try {
            $stream = [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None')
            $stream.Close()
            return
        } catch {
            if ((Get-Date) -gt $deadline) { throw "$Path is still in use after $TimeoutSec s" }
            Start-Sleep -Seconds 2
        }
    }
}

function Wait-BridgeHealthy {
    <# Polls the anonymous GET /api/health until it says Healthy (Sfera connected). #>
    param([string]$Url, [int]$TimeoutSec = 180)

    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $last = ''
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-RestMethod -Uri $Url -TimeoutSec 10
            $last = "$($response.status)"
            if ($last -eq 'Healthy') { return $true }
        } catch {
            $last = $_.Exception.Message
        }
        Start-Sleep -Seconds 5
    }

    Write-Host "Health check did not pass in $TimeoutSec s (last answer: $last)"
    return $false
}
