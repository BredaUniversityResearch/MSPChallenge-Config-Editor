<#
.SYNOPSIS  Asks for the editor settings, writes them to .env and starts docker compose.
.PARAMETER Reconfigure  Ask again even when .env exists (current values are the defaults).
.PARAMETER NoStart      Only write .env.
.PARAMETER Build        Build the image from source without asking (otherwise asked when a Dockerfile is next to the script).
.PARAMETER Down         Stop the editor and exit.
#>
[CmdletBinding()]
param([switch]$Reconfigure, [switch]$NoStart, [switch]$Build, [switch]$Down)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$envFile = Join-Path $PSScriptRoot '.env'

if ($Down) { docker compose down; exit $LASTEXITCODE }

$cur = @{}
if (Test-Path $envFile) {
    foreach ($l in Get-Content $envFile) {
        if ($l -match '^\s*([A-Z_]+)\s*=\s*(.*?)\s*$') { $cur[$Matches[1]] = $Matches[2] }
    }
}
function Ask($name, $prompt, $default) {
    $d = if ($cur.ContainsKey($name)) { $cur[$name] } else { $default }
    $a = Read-Host "$prompt [$d]"
    if ([string]::IsNullOrWhiteSpace($a)) { $d } else { $a.Trim() }
}
function AskYesNo($name, $prompt, $default) {
    $d = if ($cur.ContainsKey($name)) { $cur[$name] } else { $default }
    $a = Read-Host "$prompt (true/false) [$d]"
    if ([string]::IsNullOrWhiteSpace($a)) { $a = $d }
    if ($a -match '^(y|yes|true|1)$') { 'true' } else { 'false' }
}

if ($Reconfigure -or -not (Test-Path $envFile)) {
    Write-Host "MSP Challenge config editor setup (Enter keeps the value in brackets)`n"
    $dir  = Ask 'MSP_CONFIG_DIR' 'Config folder, or a parent folder of several (each sub folder becomes a root)' './configs'
    $dir  = $dir.Trim('"') -replace '\\', '/'
    $port = Ask 'MSP_PORT' 'Port' '8080'
    $ro   = AskYesNo 'MSP_READ_ONLY' 'Read only (no saving)' 'false'
    $net  = AskYesNo 'MSP_BIND_ALL' 'Reachable from the network? There is no login, so say false unless you know why' 'false'
    $uid = '0'; $gid = '0'
    if ($IsLinux -or $IsMacOS) {
        $uid = Ask 'MSP_UID' 'User id for written files (id -u)' (id -u)
        $gid = Ask 'MSP_GID' 'Group id for written files (id -g)' (id -g)
    }
    $image = Ask 'MSP_IMAGE' 'Image' 'docker-hub.mspchallenge.info/cradlewebmaster/msp-challenge-config-editor:latest'

    if (-not (Test-Path $dir)) {
        if ((Read-Host "'$dir' does not exist. Create it? (y/n) [y]") -notmatch '^n') { New-Item -ItemType Directory -Path $dir | Out-Null }
    }
    @(
        "MSP_CONFIG_DIR=$dir"
        "MSP_PORT=$port"
        "MSP_BIND=$(if ($net -eq 'true') { '0.0.0.0' } else { '127.0.0.1' })"
        "MSP_BIND_ALL=$net"
        "MSP_READ_ONLY=$ro"
        "MSP_UID=$uid"
        "MSP_GID=$gid"
        "MSP_IMAGE=$image"
    ) | Set-Content -Path $envFile -Encoding ascii
    Write-Host "`nWrote $envFile"
    $cur = @{}
    foreach ($l in Get-Content $envFile) { if ($l -match '^([A-Z_]+)=(.*)$') { $cur[$Matches[1]] = $Matches[2] } }
}

if ($NoStart) { exit 0 }
# source checkout: offer a rebuild (default yes once, since the image is not on Docker Hub yet)
if (-not $Build -and (Test-Path (Join-Path $PSScriptRoot 'Dockerfile'))) {
    $a = Read-Host 'Rebuild the image from the source here? (y = build, n = pull the published image) [y]'
    if ($a -notmatch '^n') { $Build = $true }
}
if ($Build) { docker compose up -d --build } else { docker compose pull; docker compose up -d }
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
$p = if ($cur.ContainsKey('MSP_PORT')) { $cur['MSP_PORT'] } else { '8080' }
Write-Host "`nEditor running: http://localhost:$p   (stop: ./run.ps1 -Down)"
