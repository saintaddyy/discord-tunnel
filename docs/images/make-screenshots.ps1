<#
.SYNOPSIS
  Re-creates the Discord-panel screenshots in docs/images from the design preview (mod/src/renderer/preview/preview.html).

.DESCRIPTION
  Builds the mod renderer (npm --prefix mod run build), then for every shot:
    1. writes a copy of preview.html into a scratch folder with a <base href> back to the original folder (so the real
       mod/dist bundle is used), a wider sidebar and a small script that measures the region to keep;
    2. runs headless Edge once with --dump-dom to read that region, once with --screenshot;
    3. crops the screenshot with System.Drawing and writes docs/images/discord-<name>.png.
  The preview's own URL flags (#open&still&light&en&<scenario button text>) pick the state. The script writes only into
  the scratch folder (the page copies, Edge's throwaway profile and output) and docs/images (the six discord-*.png
  files, overwritten). The mod build it starts first (skipped with -SkipBuild) writes the git-ignored mod/dist and
  refreshes mod/src/shared/probe-targets.json from contracts/. Everything shown is the preview's made-up data; Discord
  itself, the Tunnel service and the installer are never touched or started.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File docs/images/make-screenshots.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File docs/images/make-screenshots.ps1 -EdgePath "C:\...\msedge.exe" -SkipBuild
#>
[CmdletBinding()]
param(
    [string]$EdgePath = '',
    [string]$Scratch = (Join-Path ([IO.Path]::GetTempPath()) 'tunnel-screenshots'),
    [int]$Scale = 2,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$outDir = $PSScriptRoot
$previewDir = Join-Path $repo 'mod\src\renderer\preview'
$previewFile = Join-Path $previewDir 'preview.html'

if (-not $EdgePath) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe')
    )
    $EdgePath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $EdgePath -or -not (Test-Path -LiteralPath $EdgePath)) { throw 'msedge.exe not found; pass -EdgePath.' }

if (-not $SkipBuild) {
    & npm --prefix (Join-Path $repo 'mod') run build
    if ($LASTEXITCODE -ne 0) { throw "mod build failed ($LASTEXITCODE)" }
}
if (-not (Test-Path -LiteralPath (Join-Path $repo 'mod\dist\renderer.js'))) { throw 'mod/dist/renderer.js is missing; run without -SkipBuild.' }

New-Item -ItemType Directory -Force -Path $Scratch | Out-Null
$profileDir = Join-Path $Scratch 'edge-profile'

# Text of the preview's "service not running" button, kept ASCII so the script reads the same under any code page.
$serviceDown = [regex]::Unescape('\u0421\u043b\u0443\u0436\u0431\u0430 \u043d\u0435 \u0437\u0430\u043f\u0443\u0449\u0435\u043d\u0430')

# name, URL flags (preview.html hash), sidebar width in CSS px, window size in CSS px.
# The popout shots use the preview's default state: zapret updates configured, nothing new to install.
$shots = @(
    @{ Name = 'discord-plate';          Flags = 'still';                              Sidebar = 420; W = 1000; H = 720 },
    @{ Name = 'discord-popout';         Flags = 'still&open';                         Sidebar = 420; W = 1000; H = 1000 },
    @{ Name = 'discord-service-down';   Flags = "still&open&$serviceDown";            Sidebar = 420; W = 1000; H = 1000 },
    @{ Name = 'discord-light';          Flags = 'still&open&light';                   Sidebar = 420; W = 1000; H = 1000 },
    @{ Name = 'discord-en';             Flags = 'still&open&en';                      Sidebar = 420; W = 1000; H = 1000 },
    @{ Name = 'discord-plate-en';       Flags = 'still&en';                           Sidebar = 420; W = 1000; H = 720 }
)

$baseHref = ([Uri]($previewDir.TrimEnd('\') + '\')).AbsoluteUri
$source = [IO.File]::ReadAllText($previewFile, [Text.Encoding]::UTF8)

function Invoke-Edge([string[]]$EdgeArgs, [string]$StdOut) {
    $p = Start-Process -FilePath $EdgePath -ArgumentList $EdgeArgs -PassThru -Wait -WindowStyle Hidden `
        -RedirectStandardOutput $StdOut -RedirectStandardError (Join-Path $Scratch 'edge-stderr.txt')
    return $p.ExitCode
}

foreach ($s in $shots) {
    $inject = @"
<base href="$baseHref">
<style>.sidebar_a4d4d9 { width: $($s.Sidebar)px !important; } .demo_x1 { display: none; }</style>
"@
    # After the preview has settled: keep the user area (call plate, user bar) and the popout, if one is open.
    $measure = @'
<script>
setTimeout(function () {
  var els = [document.querySelector('.panels_a4d4d9'), document.querySelector('.tunnel-popout')].filter(Boolean);
  var r = els.map(function (e) { return e.getBoundingClientRect(); });
  var x0 = Math.min.apply(null, r.map(function (b) { return b.left; })), y0 = Math.min.apply(null, r.map(function (b) { return b.top; }));
  var x1 = Math.max.apply(null, r.map(function (b) { return b.right; })), y1 = Math.max.apply(null, r.map(function (b) { return b.bottom; }));
  var pad = 16, sb = document.querySelector('.sidebar_a4d4d9').getBoundingClientRect();
  x0 = Math.max(0, Math.min(x0, sb.left) - 8); y0 = Math.max(0, y0 - pad);
  x1 = Math.min(innerWidth, x1 + pad); y1 = Math.min(innerHeight, y1);
  // Rows are measured from the bottom: the user area is pinned there, and a headless screenshot's viewport height can
  // differ from the --dump-dom run's.
  document.documentElement.setAttribute('data-crop', [x0, innerHeight - y0, x1 - x0, innerHeight - y1].map(Math.round).join(','));
}, 1500);
</script>
'@
    $html = $source.Replace('<head>', "<head>`n$inject").Replace('</body>', "$measure`n</body>")
    $page = Join-Path $Scratch "$($s.Name).html"
    [IO.File]::WriteAllText($page, $html, (New-Object Text.UTF8Encoding($false)))
    $url = ([Uri]$page).AbsoluteUri + '#' + [Uri]::EscapeDataString($s.Flags).Replace('%26', '&')

    $common = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--allow-file-access-from-files',
        "--user-data-dir=`"$profileDir`"", "--window-size=$($s.W),$($s.H)", "--force-device-scale-factor=$Scale",
        '--virtual-time-budget=4000')

    $domFile = Join-Path $Scratch "$($s.Name).dom.html"
    Invoke-Edge ($common + @('--dump-dom', "`"$url`"")) $domFile | Out-Null
    $dom = [IO.File]::ReadAllText($domFile, [Text.Encoding]::UTF8)
    if ($dom -notmatch 'data-crop="(\d+),(\d+),(\d+),(\d+)"') { throw "$($s.Name): crop region not found in the dumped DOM" }
    $c = 1..4 | ForEach-Object { [int]$Matches[$_] * $Scale }   # left, rows above bottom (top edge), width, rows above bottom (bottom edge)

    $full = Join-Path $Scratch "$($s.Name).full.png"
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full }
    Invoke-Edge ($common + @("--screenshot=`"$full`"", "`"$url`"")) (Join-Path $Scratch 'edge-stdout.txt') | Out-Null
    if (-not (Test-Path -LiteralPath $full)) { throw "$($s.Name): Edge wrote no screenshot" }

    $img = [System.Drawing.Bitmap]::FromFile($full)
    try {
        $crop = New-Object System.Drawing.Rectangle $c[0], ($img.Height - $c[1]), $c[2], ($c[1] - $c[3])
        $crop = [System.Drawing.Rectangle]::Intersect($crop, (New-Object System.Drawing.Rectangle 0, 0, $img.Width, $img.Height))
        $part = $img.Clone($crop, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $dest = Join-Path $outDir "$($s.Name).png"
            $part.Save($dest, [System.Drawing.Imaging.ImageFormat]::Png)
            '{0,-24} {1}x{2}  {3:N0} KB' -f $s.Name, $crop.Width, $crop.Height, ((Get-Item -LiteralPath $dest).Length / 1KB)
        } finally { $part.Dispose() }
    } finally { $img.Dispose() }
}
