<#
.SYNOPSIS
    One-time step on the bridge host: moves the Sfera and ApiKeys sections out of the old, hand-edited
    appsettings files into appsettings.Secrets.json. Nothing else on the host is changed.

.DESCRIPTION
    Run it before the first deploy of the version with appsettings.Secrets.json, first with -WhatIf.

    1. Reads the configuration the running service has now, in the order the bridge reads it: appsettings.json,
       appsettings.{Environment}.json, environment variables (machine, then the service), SFERA_* / API_KEY / API_PORT.
    2. Copies appsettings*.json to a backup folder open to administrators and SYSTEM only.
    3. Writes appsettings.Secrets.json (UTF-8) with the effective Sfera and ApiKeys, open to administrators, SYSTEM and
       the account of the service only.
    4. Compares that configuration with the one after the deploy (the repository's appsettings.json, the secrets file,
       the environment with ASPNETCORE_ENVIRONMENT=Production) and lists the keys that differ. Names only, never values.

    -WhatIf does 1 and 4 and writes nothing. Not read: AppParameters of the service (a warning says so) and the user
    environment of its account.

    Exit code: 0 no difference, 2 differences listed (decide on each before the deploy), 1 error.

.PARAMETER ServiceName
    The NSSM service that runs NexoSferaApi.exe.

.PARAMETER NewAppSettings
    appsettings.json of the new version. Default: next to this script (release package) or ..\src (checkout).

.PARAMETER NewEnvironment
    NAME=value variables the service gets with the deploy besides ASPNETCORE_ENVIRONMENT=Production, comma separated,
    e.g. Swagger__Enabled=true,DocumentRemoval__Enabled=true. Used in the comparison only.

.PARAMETER BackupRoot
    Existing folder in which the backup folder is created. Default: %ProgramData%. It must be owned by Administrators or
    SYSTEM, must not be a link and must not let other accounts delete, change permissions or take ownership. The script
    never creates or changes it.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\migrate-config.ps1 -ServiceName NexoSferaApi -WhatIf
#>
#Requires -Version 5.1
#Requires -PSEdition Desktop
#Requires -RunAsAdministrator

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [string]$ServiceName,
    [string]$NewAppSettings = '',
    [string[]]$NewEnvironment = @(),
    [string]$BackupRoot = $env:ProgramData
)

$ErrorActionPreference = 'Stop'
$secretsFileName = 'appsettings.Secrets.json'
$secretSections = @('Sfera', 'ApiKeys')
$invariant = [Globalization.CultureInfo]::InvariantCulture
$ignoreCase = [StringComparison]::OrdinalIgnoreCase

# The same list as HostSettings.EnvironmentVariables (HostSettingsTests compares them).
$environmentMappings = @{
    'SFERA_SERVER'            = 'Sfera:Server'
    'SFERA_DATABASE'          = 'Sfera:Database'
    'SFERA_USE_WINDOWS_AUTH'  = 'Sfera:UseWindowsAuth'
    'SFERA_SQL_LOGIN'         = 'Sfera:SqlLogin'
    'SFERA_SQL_PASSWORD'      = 'Sfera:SqlPassword'
    'SFERA_NEXO_LOGIN'        = 'Sfera:NexoLogin'
    'SFERA_NEXO_PASSWORD'     = 'Sfera:NexoPassword'
    'SFERA_PRODUCT'           = 'Sfera:Product'
    'SFERA_NEXO_INSTALL_PATH' = 'Sfera:NexoInstallPath'
    'SFERA_AUTO_SYNC_SDK'     = 'Sfera:AutoSyncSdk'
    'API_KEY'                 = 'ApiKeys:Keys:0:Key'
    'API_PORT'                = 'Kestrel:Endpoints:Http:Url'
}

# --- Configuration as .NET sees it: one flat "Section:Key" dictionary, names ignore case ---

function New-FlatConfig {
    New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
}

function Get-Entry($Flat, [string]$Key) {
    if ($Flat.ContainsKey($Key)) { return $Flat[$Key] }
}

function Add-JsonNode($Node, [string]$Path, $Into) {
    if ($Node -is [Management.Automation.PSCustomObject]) {
        $properties = @($Node.PSObject.Properties)
        foreach ($property in $properties) {
            $childPath = $property.Name
            if ($Path) { $childPath = $Path + ':' + $property.Name }
            Add-JsonNode $property.Value $childPath $Into
        }
        if ($properties.Count -eq 0 -and $Path) { $Into[$Path] = $null }
    }
    elseif ($Node -is [array]) {
        for ($i = 0; $i -lt $Node.Count; $i++) { Add-JsonNode $Node[$i] ($Path + ':' + $i) $Into }
        if ($Node.Count -eq 0) { $Into[$Path] = $null }
    }
    else {
        $Into[$Path] = $Node
    }
}

function Add-JsonText([string]$Text, [string]$Name, $Into) {
    # The bridge accepts comments and trailing commas, ConvertFrom-Json of PowerShell 5.1 does not. Strings stay as they are.
    $string = '("(?:\\.|[^"\\])*")'
    $clean = [regex]::Replace($Text, $string + '|//[^\r\n]*|/\*[\s\S]*?\*/', '$1')
    $clean = [regex]::Replace($clean, $string + '|,(?=\s*[}\]])', '$1')
    $json = $null
    try { $json = ConvertFrom-Json -InputObject $clean }
    catch { } # Its message quotes the whole text, secrets included.
    if ($json -isnot [Management.Automation.PSCustomObject]) { throw "$Name is not a JSON object that can be read." }
    Add-JsonNode $json '' $Into
}

function Add-JsonFile([string]$Path, $Into) {
    if (Test-Path -LiteralPath $Path) {
        # Never Get-Content without -Encoding: 5.1 reads UTF-8 without a BOM as ANSI and breaks Polish letters.
        Add-JsonText ([IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8)) $Path $Into
    }
}

function Add-EnvironmentLayer($Environment, $Into) {
    foreach ($pair in $Environment.GetEnumerator()) {
        $key = $pair.Key.Replace('__', ':')
        if ($key.Contains(':')) { $Into[$key] = $pair.Value }
    }
    foreach ($pair in $Environment.GetEnumerator()) {
        $key = $pair.Key.Replace('__', ':')
        if ($key.StartsWith('SFERA_', $ignoreCase) -and $key.Contains(':')) { $Into[$key.Substring(6)] = $pair.Value }
    }
    foreach ($mapping in $environmentMappings.GetEnumerator()) {
        $value = Get-Entry $Environment $mapping.Key
        if ($value) {
            if ($mapping.Key -eq 'API_PORT') { $value = 'http://0.0.0.0:' + $value }
            $Into[$mapping.Value] = $value
            # As HostSettings.MapEnvironmentVariables: this key is never an admin, whatever the entry it replaces says.
            if ($mapping.Key -eq 'API_KEY') { $Into['ApiKeys:Keys:0:IsAdmin'] = $false }
        }
    }
}

function Add-EnvironmentEntries([string[]]$Entries, $Into) {
    foreach ($entry in $Entries) {
        $separator = ([string]$entry).IndexOf('=')
        if ($separator -gt 0) { $Into[$entry.Substring(0, $separator)] = $entry.Substring($separator + 1) }
    }
}

# WebApplication.CreateBuilder: DOTNET_ENVIRONMENT wins over ASPNETCORE_ENVIRONMENT.
function Get-EnvironmentName($Environment) {
    foreach ($variable in @('DOTNET_ENVIRONMENT', 'ASPNETCORE_ENVIRONMENT')) {
        $name = Get-Entry $Environment $variable
        if ($name) { return $name }
    }
    return 'Production'
}

function Get-ValueText($Value) {
    if ($null -eq $Value) { return '' }
    $text = [Convert]::ToString($Value, $invariant)
    if ($text -eq 'true' -or $text -eq 'false') { return $text.ToLowerInvariant() }
    return $text
}

# Names of the keys whose value differs. A missing key, null and an empty text are the same.
function Compare-Config($Before, $After) {
    $names = New-Object 'System.Collections.Generic.SortedSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($pair in $Before.GetEnumerator()) { [void]$names.Add($pair.Key) }
    foreach ($pair in $After.GetEnumerator()) { [void]$names.Add($pair.Key) }
    foreach ($name in $names) {
        $old = Get-ValueText (Get-Entry $Before $name)
        $new = Get-ValueText (Get-Entry $After $name)
        if ($old -cne $new) {
            $change = 'changed'
            if ($new -eq '') { $change = 'lost' }
            elseif ($old -eq '') { $change = 'added' }
            [pscustomobject]@{ Key = $name; Change = $change }
        }
    }
}

# JSON of everything under a key. Built by hand: ConvertTo-Json of 5.1 cuts deep trees and rewrites some arrays.
function ConvertTo-JsonText($Flat, [string]$Path, [string]$Indent) {
    $prefix = $Path + ':'
    $names = New-Object 'System.Collections.Generic.List[string]'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($pair in $Flat.GetEnumerator()) {
        if ($pair.Key.StartsWith($prefix, $ignoreCase)) {
            $name = $pair.Key.Substring($prefix.Length).Split(':')[0]
            if ($seen.Add($name)) { $names.Add($name) }
        }
    }

    if ($names.Count -eq 0) {
        $value = Get-Entry $Flat $Path
        if ($null -eq $value) { return 'null' }
        if ($value -is [bool]) { return $value.ToString().ToLowerInvariant() }
        if ($value -is [string]) { return (ConvertTo-Json -InputObject "$value" -Compress) }
        return [Convert]::ToString($value, $invariant)
    }

    $isArray = $true
    for ($i = 0; $i -lt $names.Count; $i++) {
        if (-not $seen.Contains([string]$i)) { $isArray = $false }
    }

    $inner = $Indent + '  '
    $lines = New-Object 'System.Collections.Generic.List[string]'
    for ($i = 0; $i -lt $names.Count; $i++) {
        if ($isArray) {
            $lines.Add($inner + (ConvertTo-JsonText $Flat ($prefix + $i) $inner))
        }
        else {
            $label = ConvertTo-Json -InputObject $names[$i] -Compress
            $lines.Add($inner + $label + ': ' + (ConvertTo-JsonText $Flat ($prefix + $names[$i]) $inner))
        }
    }

    $open = '{'
    $close = '}'
    if ($isArray) { $open = '['; $close = ']' }
    return $open + "`r`n" + ($lines -join ",`r`n") + "`r`n" + $Indent + $close
}

# --- Access: administrators and SYSTEM, by SID because the names are translated in a Polish Windows ---

$systemSid = New-Object Security.Principal.SecurityIdentifier 'S-1-5-18'
$administratorsSid = New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'

function Get-ServiceSid([string]$Account) {
    switch -Regex ($Account) {
        '^$|^LocalSystem$' { return $systemSid }
        '\\LocalService$' { return New-Object Security.Principal.SecurityIdentifier 'S-1-5-19' }
        '\\NetworkService$' { return New-Object Security.Principal.SecurityIdentifier 'S-1-5-20' }
    }
    $name = $Account
    if ($name.StartsWith('.\')) { $name = $env:COMPUTERNAME + $name.Substring(1) }
    return (New-Object Security.Principal.NTAccount $name).Translate([Security.Principal.SecurityIdentifier])
}

function New-BackupFolderSecurity {
    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetOwner($administratorsSid)
    $security.SetAccessRuleProtection($true, $false)
    $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    foreach ($sid in @($systemSid, $administratorsSid)) {
        $security.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', $inherit, 'None', 'Allow')))
    }
    return $security
}

function New-SecretsFileSecurity($ServiceSid) {
    $security = New-Object Security.AccessControl.FileSecurity
    $security.SetOwner($administratorsSid)
    $security.SetAccessRuleProtection($true, $false)
    # Modify, not Read: PUT /api/settings/connection replaces the file.
    $security.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($ServiceSid, 'Modify', 'Allow')))
    foreach ($sid in @($systemSid, $administratorsSid)) {
        $security.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'Allow')))
    }
    return $security
}

# Whoever owns a folder can change its access, and a link leads somewhere else.
function Assert-TrustedOwner([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$Path is a link (reparse point)." }
    $owner = $item.GetAccessControl([Security.AccessControl.AccessControlSections]::Owner).GetOwner([Security.Principal.SecurityIdentifier])
    if (@($systemSid.Value, $administratorsSid.Value) -notcontains $owner.Value) {
        throw "$Path is not owned by Administrators or SYSTEM."
    }
}

# Nobody else may remove or swap what is created in the folder. Creating files in it, as Users may in ProgramData, is fine.
function Assert-TrustedParent([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "$Path is not an existing folder." }
    Assert-TrustedOwner $Path
    # Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership and the generic "all".
    $dangerous = 0x10000 -bor 0x40 -bor 0x40000 -bor 0x80000 -bor 0x10000000
    $security = (Get-Item -LiteralPath $Path -Force).GetAccessControl([Security.AccessControl.AccessControlSections]::Access)
    foreach ($rule in $security.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -ne [Security.AccessControl.AccessControlType]::Allow) { continue }
        # Inherit-only rules (CREATOR OWNER) apply to children; the backup folder does not inherit.
        if ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) { continue }
        if (@($systemSid.Value, $administratorsSid.Value) -contains $rule.IdentityReference.Value) { continue }
        if (([int]$rule.FileSystemRights) -band $dangerous) { throw "$Path can be changed by accounts other than Administrators and SYSTEM." }
    }
}

# Reads back what is on the disk: no inherited access and nobody besides the given accounts.
function Assert-RestrictedAccess([string]$Path, [string[]]$AllowedSids) {
    Assert-TrustedOwner $Path
    $security = (Get-Item -LiteralPath $Path -Force).GetAccessControl([Security.AccessControl.AccessControlSections]::Access)
    if (-not $security.AreAccessRulesProtected) { throw "$Path inherits access from its parent folder." }
    foreach ($rule in $security.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($AllowedSids -notcontains $rule.IdentityReference.Value) { throw "$Path is open to other accounts." }
    }
}

# --- The service: folder, account, environment ---

$serviceKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\' + $ServiceName
if (-not (Test-Path -LiteralPath ($serviceKey + '\Parameters'))) { throw "There is no NSSM service named $ServiceName." }
$service = Get-ItemProperty -LiteralPath $serviceKey
$nssm = Get-ItemProperty -LiteralPath ($serviceKey + '\Parameters')

$configFolder = $nssm.AppDirectory
if (-not $configFolder) { $configFolder = Split-Path -Parent $nssm.Application }
$configFolder = (Resolve-Path -LiteralPath $configFolder).ProviderPath
$oldAppSettings = Join-Path $configFolder 'appsettings.json'
$secretsPath = Join-Path $configFolder $secretsFileName
$serviceSid = Get-ServiceSid $service.ObjectName

if (-not (Test-Path -LiteralPath $oldAppSettings)) { throw "$oldAppSettings does not exist." }
if (Test-Path -LiteralPath $secretsPath) {
    throw "$secretsPath already exists, so the secrets were moved before. To start again, move that file away first."
}
if ($nssm.AppParameters) {
    Write-Warning 'The service has AppParameters. Settings given on the command line are not part of this comparison.'
}

if (-not $NewAppSettings) {
    $NewAppSettings = Join-Path $PSScriptRoot 'appsettings.json'
    if (-not (Test-Path -LiteralPath $NewAppSettings)) { $NewAppSettings = Join-Path $PSScriptRoot '..\src\appsettings.json' }
}
$NewAppSettings = (Resolve-Path -LiteralPath $NewAppSettings).ProviderPath
if ($NewAppSettings -eq $oldAppSettings) {
    throw 'NewAppSettings is the file of the running service. Run the script from the new release package or a separate checkout.'
}

$environment = New-FlatConfig
if ($nssm.AppEnvironment) {
    Add-EnvironmentEntries $nssm.AppEnvironment $environment # NSSM: replaces the inherited environment
}
else {
    foreach ($pair in [Environment]::GetEnvironmentVariables('Machine').GetEnumerator()) { $environment[$pair.Key] = $pair.Value }
    Add-EnvironmentEntries $service.Environment $environment
}
Add-EnvironmentEntries $nssm.AppEnvironmentExtra $environment

# --- Before: what the running service uses ---

$oldEnvironmentName = Get-EnvironmentName $environment
$before = New-FlatConfig
Add-JsonFile $oldAppSettings $before
Add-JsonFile (Join-Path $configFolder "appsettings.$oldEnvironmentName.json") $before
Add-EnvironmentLayer $environment $before

foreach ($section in $secretSections) {
    $found = @($before.GetEnumerator() | Where-Object { $_.Key.StartsWith($section + ':', $ignoreCase) -and (Get-ValueText $_.Value) })
    if ($found.Count -eq 0) { throw "The configuration in $configFolder has no $section section." }
}

$sections = foreach ($section in $secretSections) { '  "' + $section + '": ' + (ConvertTo-JsonText $before $section '  ') }
$secretsJson = "{`r`n" + ($sections -join ",`r`n") + "`r`n}`r`n"

# --- After: the new version with the secrets file ---

$newVariables = @($NewEnvironment | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($variable in $newVariables) {
    if ($variable.IndexOf('=') -lt 1) { throw 'NewEnvironment takes NAME=value entries.' }
}
$environment['ASPNETCORE_ENVIRONMENT'] = 'Production'
Add-EnvironmentEntries $newVariables $environment
$newEnvironmentName = Get-EnvironmentName $environment
if ($newEnvironmentName -ne 'Production') {
    throw 'The service would not run as Production: DOTNET_ENVIRONMENT (service or machine) wins over ASPNETCORE_ENVIRONMENT. Remove it first.'
}

$after = New-FlatConfig
Add-JsonFile $NewAppSettings $after
foreach ($pair in $after.GetEnumerator()) {
    if ($secretSections -contains $pair.Key.Split(':')[0]) {
        throw "$NewAppSettings holds Sfera or ApiKeys, so it is not the repository's file. Use the one from the release package."
    }
}
Add-JsonFile (Join-Path $configFolder 'appsettings.Production.json') $after
Add-JsonText $secretsJson 'The generated secrets file' $after
Add-EnvironmentLayer $environment $after

$differences = @(Compare-Config $before $after)
$lostSecrets = @($differences | Where-Object { $secretSections -contains $_.Key.Split(':')[0] })
if ($lostSecrets.Count -gt 0) {
    throw ('Nothing was written: these keys would not be carried over unchanged: ' + (($lostSecrets | ForEach-Object { $_.Key }) -join ', '))
}

# --- Write ---

$BackupRoot = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($BackupRoot)
try { Assert-TrustedParent $BackupRoot }
catch { throw "$($_.Exception.Message) Nothing was written. Choose another existing folder with -BackupRoot." }
$backup = Join-Path $BackupRoot ('NexoSferaApi-config-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N'))
if ($PSCmdlet.ShouldProcess($backup, 'Back up appsettings*.json (administrators and SYSTEM only)')) {
    # CreateDirectory accepts an existing folder and leaves its access as it is, so refuse one and check the result.
    if (Test-Path -LiteralPath $backup) { throw "$backup already exists." }
    [void][IO.Directory]::CreateDirectory($backup, (New-BackupFolderSecurity))
    Assert-RestrictedAccess $backup @($systemSid.Value, $administratorsSid.Value)
    Get-ChildItem -LiteralPath $configFolder -Filter 'appsettings*.json' -File |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $backup }
}

if ($PSCmdlet.ShouldProcess($secretsPath, 'Write Sfera and ApiKeys (administrators, SYSTEM and the service account only)')) {
    # Created with its access already restricted, and named .tmp until complete.
    $temporary = $secretsPath + '.tmp'
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    $bytes = (New-Object Text.UTF8Encoding $false).GetBytes($secretsJson)
    # CreateNew fails on an existing file: opening one would keep the access somebody else gave it.
    $stream = New-Object IO.FileStream($temporary, [IO.FileMode]::CreateNew, [Security.AccessControl.FileSystemRights]::Write,
        [IO.FileShare]::None, 4096, [IO.FileOptions]::None, (New-SecretsFileSecurity $serviceSid))
    try {
        try {
            Assert-RestrictedAccess $temporary @($systemSid.Value, $administratorsSid.Value, $serviceSid.Value)
            $stream.Write($bytes, 0, $bytes.Length)
        }
        finally { $stream.Dispose() }
        [IO.File]::Move($temporary, $secretsPath)
    }
    catch {
        Remove-Item -LiteralPath $temporary -ErrorAction SilentlyContinue
        throw
    }

    $written = New-FlatConfig
    Add-JsonFile $secretsPath $written
    $expected = New-FlatConfig
    Add-JsonText $secretsJson 'The generated secrets file' $expected
    if (@(Compare-Config $expected $written).Count -gt 0) { throw "$secretsPath does not hold what was written. Delete it and try again." }
}

# --- Report: names only ---

Write-Host "Service $ServiceName, folder $configFolder, environment now: $oldEnvironmentName"
$variableNames = @($nssm.AppEnvironmentExtra | Where-Object { $_ } | ForEach-Object { $_.Split('=')[0] })
$toKeep = @($variableNames | Where-Object {
    $_ -notin @('ASPNETCORE_ENVIRONMENT', 'API_KEY') -and $_ -notlike 'SFERA_*' -and $_ -notlike 'Sfera__*' -and $_ -notlike 'ApiKeys__*'
})
if ($toKeep.Count -gt 0) {
    Write-Host ('Give these variables again in nssm set AppEnvironmentExtra, it replaces the whole list: ' + ($toKeep -join ', '))
}
Write-Host 'Sfera and ApiKeys: carried over unchanged (values set by SFERA_* and API_KEY are in the secrets file too).'

if ($differences.Count -eq 0) {
    Write-Host 'The rest of the configuration stays the same after the deploy.'
    exit 0
}

Write-Host 'These keys will be different after the deploy. Keep a value with a variable of the service (Section__Key=value):'
foreach ($difference in $differences) { Write-Host ('  {0,-8} {1}' -f $difference.Change, $difference.Key) }
exit 2
