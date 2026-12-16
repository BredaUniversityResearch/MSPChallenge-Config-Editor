<#
.SYNOPSIS  Asks for the editor settings, writes .env (and docker-compose.yml when it is missing) and starts the editor.
           Works on its own: no other file is needed, the image is pulled from the MSP Challenge Docker Hub.
.PARAMETER Reconfigure  Ask again even when .env exists (current values are the defaults).
.PARAMETER NoStart      Only write the files.
.PARAMETER Build        Build the image from the source here without asking (only with a source checkout).
.PARAMETER Rebuild      Like -Build, but without the Docker layer cache (a full rebuild).
.PARAMETER Version      Version of the image to build (default: the content of version.txt of the MSP Challenge server, dev branch).
.PARAMETER Down         Stop the editor and exit.
#>
[CmdletBinding()]
param([switch]$Reconfigure, [switch]$NoStart, [switch]$Build, [switch]$Rebuild, [switch]$Down, [string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$envFile = Join-Path $PSScriptRoot '.env'
$composeFile = Join-Path $PSScriptRoot 'docker-compose.yml'
$onUnix = ($PSVersionTable.PSEdition -eq 'Core') -and ($IsLinux -or $IsMacOS)
# under sudo the files should belong to the person who called it
$ownerUid = if ($env:SUDO_UID) { $env:SUDO_UID } elseif ($onUnix) { (id -u) } else { '0' }
$ownerGid = if ($env:SUDO_GID) { $env:SUDO_GID } elseif ($onUnix) { (id -g) } else { '0' }

# the compose file for a run without source: the image from Docker Hub (a checkout has its own, with a build section)
$composeText = @'
# Written by run.ps1. Every setting is an env var (or a line in .env) with a default.
services:
  editor:
    image: docker-hub.mspchallenge.info/cradlewebmaster/msp-challenge-config-editor:latest
    restart: unless-stopped
    ports:
      - "${MSP_BIND:-127.0.0.1}:${MSP_PORT:-8080}:8080"
    volumes:
      - "${MSP_CONFIG_DIR:-./configs}:/data"
    # 0:0 = root (fine on Windows/macOS); on Linux your own ids, so written files stay yours
    user: "${MSP_UID:-0}:${MSP_GID:-0}"
    environment:
      MSP_READ_ONLY: "${MSP_READ_ONLY:-false}"
      # field schema: a file path inside the container (mount it) or an http(s) URL; empty = the copy built into the image
      MSP_SCHEMA: "${MSP_SCHEMA:-}"
'@

$versionUrl = 'https://raw.githubusercontent.com/BredaUniversityResearch/MSPChallenge-Server/refs/heads/dev/version.txt'
$versionRx = '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$'
# the version of the image: given, else version.txt of the server (dev branch), else asked
function Get-EditorVersion($given) {
    if ($given) {
        if ($given -notmatch $versionRx) { throw "'$given' is not a version (like 6.0.5)." }
        return $given
    }
    $v = $null
    try { $v = ([string](Invoke-WebRequest -Uri $versionUrl -UseBasicParsing -TimeoutSec 15).Content).Trim() }
    catch { Write-Host "Could not read $versionUrl : $($_.Exception.Message)" }
    if ($v -match $versionRx) { Write-Host "Version from the server repository: $v"; return $v }
    if ($v) { Write-Host "version.txt holds '$v', which is not a version." }
    while ($true) {
        $a = (Read-Host 'Version for the image (like 6.0.5)').Trim()
        if ($a -match $versionRx) { return $a }
        Write-Host "'$a' is not a version."
    }
}

# compose only reads a file called .env on its own, so ours is passed explicitly
$envArg = if (Test-Path $envFile) { @('--env-file', $envFile) } else { @() }
if ($Down) { docker compose @envArg down; exit $LASTEXITCODE }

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
    if ($onUnix) {
        $uid = Ask 'MSP_UID' 'User id for written files' $ownerUid
        $gid = Ask 'MSP_GID' 'Group id for written files' $ownerGid
    }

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
    ) | Set-Content -Path $envFile -Encoding ascii
    Write-Host "`nWrote $envFile"
    $cur = @{}
    foreach ($l in Get-Content $envFile) { if ($l -match '^([A-Z_]+)=(.*)$') { $cur[$Matches[1]] = $Matches[2] } }
}
if (-not (Test-Path $composeFile)) {
    Set-Content -Path $composeFile -Value $composeText -Encoding ascii
    Write-Host "Wrote $composeFile"
}
if ($onUnix -and $env:SUDO_UID) {
    foreach ($f in @($envFile, $composeFile, $cur['MSP_CONFIG_DIR'])) { if ($f -and (Test-Path $f)) { chown "${ownerUid}:${ownerGid}" $f } }
}

if ($NoStart) { exit 0 }
# source checkout: offer a rebuild; without the source there is nothing to build, the image is pulled
$hasSource = Test-Path (Join-Path $PSScriptRoot 'Dockerfile')
if ($Rebuild) { $Build = $true }
if ($hasSource -and -not $Build) {
    $a = Read-Host 'Rebuild the image from the source here? (y = build, n = pull the published image) [y]'
    if ($a -notmatch '^n') { $Build = $true }
}
if ($Build -and -not $hasSource) { throw 'There is no Dockerfile next to run.ps1, so the image cannot be built here.' }
$envArg = @('--env-file', $envFile)
if ($Build) { $Version = Get-EditorVersion $Version; $env:MSP_EDITOR_VERSION = $Version }
if ($Rebuild) {
    docker compose @envArg build --no-cache
    if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
    docker compose @envArg up -d
}
elseif ($Build) { docker compose @envArg up -d --build } else { docker compose @envArg pull; docker compose @envArg up -d }
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
if ($Build) {
    # the image was built as <repository>:latest (or MSP_IMAGE); the version tag is added next to it, pushing is manual
    $image = if ($cur.ContainsKey('MSP_IMAGE')) { $cur['MSP_IMAGE'] } else { 'docker-hub.mspchallenge.info/cradlewebmaster/msp-challenge-config-editor:latest' }
    $repo = $image -replace ':[^:/]+$', ''
    docker tag $image "${repo}:$Version"
    if ($LASTEXITCODE -ne 0) { throw 'docker tag failed' }
    Write-Host "Built $repo with the tags: latest (or as set in MSP_IMAGE) and $Version. Push them yourself:"
    Write-Host "  docker push ${repo}:$Version ; docker push $image"
}
$p = if ($cur.ContainsKey('MSP_PORT')) { $cur['MSP_PORT'] } else { '8080' }
Write-Host "`nEditor running: http://localhost:$p   (stop: ./run.ps1 -Down)"
