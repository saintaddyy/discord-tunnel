<#
.SYNOPSIS
  Downloads the pinned Flowseal zapret-discord-youtube release zip into artifacts\zapret\ and checks its SHA-256.

.DESCRIPTION
  The zip is data only: this script never extracts or runs anything from it.
  Since 1.0.1 package.ps1 runs it as a build-time check only (the release exists at the address the installer downloads
  from and its hash is the approved one); the zip is no longer embedded in Tunnel.exe.
  Exit codes:
    0  downloaded, hash matches the GitHub digest (if any) and approved-versions.json
    1  failure (network, digest mismatch, hash differs from approved-versions.json, bad version)
    2  downloaded, but the version is not listed in approved-versions.json: needs owner approval (hash printed)
    3  the downloaded file vanished right after the download (antivirus quarantine?) - the owner decides, nothing is changed
#>
[CmdletBinding()]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $Version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'zapret.version') -TotalCount 1).Trim()
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$' -or $Version.Contains('..')) {
    Write-Error "Unsafe version name '$Version'"
    exit 1
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$headers = @{ 'User-Agent' = 'Tunnel-build'; 'Accept' = 'application/vnd.github+json' }
# CI (GitHub Actions) passes its read-only token: unauthenticated API calls from shared runner IPs hit the rate limit.
# It is sent to the api.github.com release lookup only, never to the download.
if ($env:GITHUB_TOKEN) { $headers['Authorization'] = "Bearer $env:GITHUB_TOKEN" }
$assetName = "zapret-discord-youtube-$Version.zip"
$outDir = Join-Path $repoRoot 'artifacts\zapret'
$outFile = Join-Path $outDir $assetName

try {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/tags/$Version" -Headers $headers -UseBasicParsing
    $asset = @($release.assets | Where-Object { $_.name -eq $assetName })
    if ($asset.Count -ne 1) {
        Write-Error "Release $Version has no single asset named $assetName"
        exit 1
    }
    $asset = $asset[0]
    $url = [string]$asset.browser_download_url
    if (-not $url.StartsWith('https://github.com/Flowseal/zapret-discord-youtube/releases/download/', [StringComparison]::Ordinal)) {
        Write-Error "Unexpected asset URL $url"
        exit 1
    }

    if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
    $partFile = "$outFile.part"
    if (Test-Path -LiteralPath $partFile) { Remove-Item -LiteralPath $partFile -Force }
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $partFile -Headers @{ 'User-Agent' = 'Tunnel-build' } -UseBasicParsing
    if (Test-Path -LiteralPath $outFile) { Remove-Item -LiteralPath $outFile -Force }
    Move-Item -LiteralPath $partFile -Destination $outFile
}
catch {
    Write-Error "Download failed: $($_.Exception.Message)"
    exit 1
}

# Defender may quarantine the zip a moment after it is written. Do not touch Defender: report and stop.
Start-Sleep -Seconds 3
try {
    $item = Get-Item -LiteralPath $outFile
    $sha = (Get-FileHash -LiteralPath $outFile -Algorithm SHA256).Hash.ToLowerInvariant()
}
catch {
    Write-Host "The downloaded file $outFile is gone or unreadable right after the download (antivirus quarantine?)."
    Write-Host "Nothing was changed. The owner decides what to do."
    exit 3
}

Write-Host "File:    $($item.FullName)"
Write-Host "Size:    $($item.Length) bytes"
Write-Host "SHA-256: $sha"

$digestProp = $asset.PSObject.Properties['digest']
if ($digestProp -and $digestProp.Value) {
    $digest = [string]$digestProp.Value
    if ($digest -ne "sha256:$sha") {
        Write-Error "SHA-256 does not match the GitHub asset digest $digest"
        exit 1
    }
    Write-Host "Matches the GitHub asset digest."
}

$approvedPath = Join-Path $repoRoot 'approved-versions.json'
if (Test-Path -LiteralPath $approvedPath) {
    $approved = Get-Content -LiteralPath $approvedPath -Raw | ConvertFrom-Json
    $entry = @($approved.versions | Where-Object { $_.version -eq $Version })
    if ($entry.Count -gt 0) {
        if (([string]$entry[0].sha256).ToLowerInvariant() -ne $sha) {
            Write-Error "SHA-256 differs from approved-versions.json ($($entry[0].sha256))"
            exit 1
        }
        Write-Host "Matches approved-versions.json."
        exit 0
    }
}

Write-Host "Version $Version is not listed in approved-versions.json: needs owner approval."
exit 2
