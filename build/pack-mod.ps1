<#
.SYNOPSIS
  Tests, builds and zips the Discord mod into artifacts\mod.zip.

.DESCRIPTION
  mod.zip has loader.js at its root (the installer unpacks it into %LOCALAPPDATA%\Tunnel\mod) and exactly:
  loader.js, main\*.js, preload\preload.js, shared\protocol.js, shared\probe-targets.json, dist\renderer.js, dist\renderer.css.
  No tests, no node_modules, no renderer sources (they are bundled into dist\renderer.js).
  Entry names use forward slashes and a fixed timestamp, so the zip is the same for the same sources.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$repoRoot = Split-Path -Parent $PSScriptRoot
$modDir = Join-Path $repoRoot 'mod'
$outDir = Join-Path $repoRoot 'artifacts'
$outFile = Join-Path $outDir 'mod.zip'

function Invoke-Npm([string[]]$NpmArgs) {
    Write-Host "npm --prefix mod $($NpmArgs -join ' ')"
    & npm --prefix $modDir @NpmArgs
    if ($LASTEXITCODE -ne 0) { throw "npm $($NpmArgs -join ' ') failed with exit code $LASTEXITCODE" }
}

try {
    Invoke-Npm @('ci', '--no-audit', '--no-fund')
    Invoke-Npm @('test')
    Invoke-Npm @('run', 'build')

    $src = Join-Path $modDir 'src'
    $dist = Join-Path $modDir 'dist'
    $files = New-Object System.Collections.Generic.List[object]
    $files.Add(@('loader.js', (Join-Path $src 'loader.js')))
    foreach ($f in Get-ChildItem -LiteralPath (Join-Path $src 'main') -Filter '*.js' -File | Sort-Object Name) {
        $files.Add(@("main/$($f.Name)", $f.FullName))
    }
    $files.Add(@('preload/preload.js', (Join-Path $src 'preload\preload.js')))
    $files.Add(@('shared/protocol.js', (Join-Path $src 'shared\protocol.js')))
    $files.Add(@('shared/probe-targets.json', (Join-Path $src 'shared\probe-targets.json')))
    $files.Add(@('dist/renderer.js', (Join-Path $dist 'renderer.js')))
    $files.Add(@('dist/renderer.css', (Join-Path $dist 'renderer.css')))

    foreach ($f in $files) {
        if (-not (Test-Path -LiteralPath $f[1] -PathType Leaf)) { throw "Missing mod file $($f[1])" }
    }

    Add-Type -AssemblyName System.IO.Compression
    if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
    if (Test-Path -LiteralPath $outFile) { Remove-Item -LiteralPath $outFile -Force }

    $stamp = New-Object DateTimeOffset (2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $fs = [System.IO.File]::Open($outFile, [System.IO.FileMode]::CreateNew)
    try {
        $zip = New-Object System.IO.Compression.ZipArchive ($fs, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($f in $files) {
                $entry = $zip.CreateEntry($f[0], [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $stamp
                $es = $entry.Open()
                try {
                    $bytes = [System.IO.File]::ReadAllBytes($f[1])
                    $es.Write($bytes, 0, $bytes.Length)
                }
                finally { $es.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $fs.Dispose() }

    Write-Host "Wrote $outFile ($($files.Count) files, $((Get-Item -LiteralPath $outFile).Length) bytes)"
    exit 0
}
catch {
    Write-Host "pack-mod failed: $($_.Exception.Message)"
    exit 1
}
