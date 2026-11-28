<#
.SYNOPSIS
  Builds the single-file installer artifacts\release\Tunnel.exe with the service, the mod and the pinned zapret version and
  SHA-256 inside. The zapret zip itself is not embedded (1.0.1): the installer downloads it from flowseal's GitHub release and
  accepts it only with that SHA-256, so Tunnel.exe holds only Tunnel's own code.

.DESCRIPTION
  Steps (any failure stops the script with a non-zero exit code):
    1. dotnet test (Release, default filter; -NoDesktopTests also leaves out Category=Desktop)
    2. build\fetch-zapret.ps1 (must exit 0: the pinned release exists and its SHA-256 matches approved-versions.json; the zip
       is only checked, not embedded)
    3. build\pack-mod.ps1 -> artifacts\mod.zip
    4. dotnet publish Tunnel.Service -> artifacts\service (exactly TunnelService.exe) -> artifacts\payload
    5. zapret.version, zapret.sha256 (from approved-versions.json), mod.zip -> artifacts\payload
    6. dotnet publish Tunnel.App with TunnelPayloadDir -> artifacts\release (exactly Tunnel.exe)
    7. Payload tests (Category=Package) against the Tunnel assembly built with the same payload
  Nothing that is built or downloaded is ever run.

.PARAMETER NoDesktopTests
  Leaves out the Category=Desktop tests in step 1. They need explorer.exe of the signed-in user in the session the tests
  run in, which a CI runner does not promise. The release workflow passes this switch; .github/workflows/ci.yml uses the
  same filter. On the dev PC run without it.
#>
[CmdletBinding()]
param(
    [switch]$NoDesktopTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
$env:DOTNET_CLI_UI_LANGUAGE = 'en'

$repoRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repoRoot 'artifacts'
$serviceDir = Join-Path $artifacts 'service'
$payloadDir = Join-Path $artifacts 'payload'
$releaseDir = Join-Path $artifacts 'release'
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'zapret.version') -TotalCount 1).Trim()
# Keep in step with the "Tests" step of .github/workflows/ci.yml.
$testFilter = 'Category!=Manual&Category!=Package'
if ($NoDesktopTests) { $testFilter += '&Category!=Desktop' }

function Step([string]$Name) { Write-Host ''; Write-Host "=== $Name ===" }

function Invoke-Checked([string]$What, [scriptblock]$Block) {
    & $Block
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE" }
}

function Reset-Dir([string]$Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
    New-Item -ItemType Directory -Path $Path | Out-Null
}

function Assert-OnlyFile([string]$Dir, [string]$Name) {
    $found = @(Get-ChildItem -LiteralPath $Dir -Force -Recurse | ForEach-Object { $_.FullName.Substring($Dir.Length + 1) })
    if ($found.Count -ne 1 -or $found[0] -ne $Name) {
        throw "$Dir must contain exactly $Name, found: $($found -join ', ')"
    }
}

Push-Location -LiteralPath $repoRoot
try {
    Step 'Tests (Release)'
    Write-Host "Filter: $testFilter"
    Invoke-Checked 'dotnet test' { dotnet test Tunnel.slnx -c Release --filter $testFilter }

    Step "zapret $version"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'fetch-zapret.ps1') -Version $version
    if ($LASTEXITCODE -ne 0) { throw "fetch-zapret.ps1 exited with $LASTEXITCODE (2 = needs owner approval, 3 = file vanished after download)" }
    # The pin the installer checks the download against: the approved hash of this version, read at build time, so a later
    # change of the online list cannot change what this Tunnel.exe accepts.
    $approved = Get-Content -LiteralPath (Join-Path $repoRoot 'approved-versions.json') -Raw | ConvertFrom-Json
    $entry = @($approved.versions | Where-Object { $_.version -eq $version })
    if ($entry.Count -ne 1) { throw "approved-versions.json must list zapret $version exactly once" }
    $zapretSha = ([string]$entry[0].sha256).ToLowerInvariant()
    if ($zapretSha -notmatch '^[0-9a-f]{64}$') { throw "approved-versions.json has no valid SHA-256 for zapret $version" }
    Write-Host "Pinned: zapret $version, SHA-256 $zapretSha"

    Step 'Mod bundle'
    Invoke-Checked 'pack-mod.ps1' { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'pack-mod.ps1') }

    Step 'Publish TunnelService'
    Reset-Dir $serviceDir
    Invoke-Checked 'dotnet publish Tunnel.Service' { dotnet publish src/Tunnel.Service -c Release -o $serviceDir }
    Assert-OnlyFile $serviceDir 'TunnelService.exe'

    Step 'Payload'
    Reset-Dir $payloadDir
    Copy-Item -LiteralPath (Join-Path $serviceDir 'TunnelService.exe') -Destination (Join-Path $payloadDir 'TunnelService.exe')
    [System.IO.File]::WriteAllText((Join-Path $payloadDir 'zapret.version'), $version, (New-Object System.Text.UTF8Encoding $false))
    [System.IO.File]::WriteAllText((Join-Path $payloadDir 'zapret.sha256'), $zapretSha, (New-Object System.Text.UTF8Encoding $false))
    Copy-Item -LiteralPath (Join-Path $artifacts 'mod.zip') -Destination (Join-Path $payloadDir 'mod.zip')
    Get-ChildItem -LiteralPath $payloadDir | ForEach-Object { Write-Host ("{0,12:N0}  {1}" -f $_.Length, $_.Name) }

    Step 'Publish Tunnel.exe with the payload'
    Reset-Dir $releaseDir
    Invoke-Checked 'dotnet publish Tunnel.App' { dotnet publish src/Tunnel.App -c Release "-p:TunnelPayloadDir=$payloadDir" -o $releaseDir }
    Assert-OnlyFile $releaseDir 'Tunnel.exe'

    Step 'Payload tests'
    Invoke-Checked 'payload tests' { dotnet test tests/Tunnel.App.Tests -c Release "-p:TunnelPayloadDir=$payloadDir" --filter 'Category=Package' }

    $exe = Get-Item -LiteralPath (Join-Path $releaseDir 'Tunnel.exe')
    $sha = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Step 'Done'
    Write-Host "Path:    $($exe.FullName)"
    Write-Host ("Size:    {0:N0} bytes ({1:N1} MB)" -f $exe.Length, ($exe.Length / 1MB))
    Write-Host "SHA-256: $sha"
    exit 0
}
catch {
    Write-Host "package.ps1 failed: $($_.Exception.Message)"
    exit 1
}
finally {
    Pop-Location
}
