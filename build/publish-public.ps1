<#
.SYNOPSIS
  Adds one commit to the local branch `public` whose tree equals `main`'s tree. Never pushes.

.DESCRIPTION
  The public repository's `main` is fed from the local branch `public`: one commit per publication, each with the same tree
  as local `main` at that moment and the previous `public` commit as its parent. Local `main` keeps the private history
  and is never pushed.

  Steps (any failure stops the script before refs/heads/public changes):
    1. HEAD is `main` and the working tree is clean (no staged, unstaged or untracked files).
    2. `main` tracks no CLAUDE.md and nothing under the private design-docs folder ($privateDocs).
    3. Privacy check on main's tree (file contents and paths) and on the message.
    4. git commit-tree <main^{tree}> -p public, author/committer "discord-tunnel Dev <dev@discord-tunnel.local>".
    5. refs/heads/public moves to the new commit (only if it still points at the old one).
    6. Prints `git diff --stat public~1 public` and the push / tag commands to run by hand.

.PARAMETER Message
  First line(s) of the public commit message. "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>" is appended.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File build/publish-public.ps1 -Message "ci: GitHub Actions build and release"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Message
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$repoRoot = Split-Path -Parent $PSScriptRoot
$publicRef = 'refs/heads/public'
$identityName = 'discord-tunnel Dev'
$identityEmail = 'dev@discord-tunnel.local'
$coAuthor = 'Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>'
# The private design-docs folder (git-excluded locally), spelled in pieces like the patterns below.
$privateDocs = 'docs/' + 'super' + 'powers'

# Privacy patterns (regex, case-insensitive). This script is part of the published tree, so it names no personal value:
# the user name, the PC name and the workspace folder come from this machine, generic ones are spelled in pieces so the
# script does not match its own check, and extra ones may be listed one per line in the untracked
# .git/info/private-patterns file.
$privacyPatterns = New-Object System.Collections.Generic.List[string]
foreach ($value in @($env:USERNAME, $env:COMPUTERNAME, (Split-Path -Leaf (Split-Path -Parent $repoRoot)))) {
    # Escapes ERE metacharacters only ([regex]::Escape would also turn a space into "\ ", which ERE leaves undefined).
    if ($value -and $value.Trim().Length -ge 3) { $privacyPatterns.Add(($value.Trim() -replace '([\\.^$|?*+()\[\]{}])', '\$1')) }
}
$privacyPatterns.Add('claude\.ai/code/' + 'session')
$privacyPatterns.Add('super' + 'powers')
$extraPatterns = Join-Path $repoRoot '.git\info\private-patterns'
if (Test-Path -LiteralPath $extraPatterns -PathType Leaf) {
    foreach ($line in Get-Content -LiteralPath $extraPatterns -Encoding UTF8) {
        if ($line.Trim() -and -not $line.TrimStart().StartsWith('#')) { $privacyPatterns.Add($line.Trim()) }
    }
}

function Fail([string]$Text) {
    Write-Host "publish-public.ps1: $Text" -ForegroundColor Red
    exit 1
}

# Not named 'Git': PowerShell names are case-insensitive and a function would shadow git.exe.
function Invoke-Git {
    $out = & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed with exit code $LASTEXITCODE" }
    if ($null -ne $out) { return $out }
}

Push-Location -LiteralPath $repoRoot
try {
    # 1. On main, clean working tree.
    $branch = (& git symbolic-ref --quiet --short HEAD)
    if ($LASTEXITCODE -ne 0 -or $branch -ne 'main') { Fail "check out main first (HEAD is '$branch')." }
    $dirty = @(Invoke-Git status --porcelain=v1 --untracked-files=normal)
    if ($dirty.Count -gt 0) {
        Write-Host ($dirty -join "`n")
        Fail 'the working tree is not clean: commit or stash first.'
    }

    & git rev-parse --verify --quiet $publicRef | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail "branch 'public' does not exist." }
    $oldPublic = (Invoke-Git rev-parse $publicRef).Trim()
    $tree = (Invoke-Git rev-parse 'main^{tree}').Trim()
    if ($tree -eq (Invoke-Git rev-parse "$oldPublic^{tree}").Trim()) { Fail "public already has main's tree: nothing to publish." }

    # 2. Private files must not be tracked on main.
    $paths = @(Invoke-Git ls-tree -r --name-only --full-tree main)
    $private = @($paths | Where-Object { $_ -match '(^|/)CLAUDE\.md$' -or $_.StartsWith($privateDocs + '/', [StringComparison]::OrdinalIgnoreCase) })
    if ($private.Count -gt 0) {
        Write-Host ($private -join "`n")
        Fail "main tracks private files (CLAUDE.md or $privateDocs): remove them from the index first."
    }

    # 3. Privacy check: contents (git grep on the tree object), paths and the message.
    $patternArgs = @()
    foreach ($p in $privacyPatterns) { $patternArgs += @('-e', $p) }
    $hits = @(& git grep -n -I -i -E @patternArgs $tree)
    $grepExit = $LASTEXITCODE
    if ($grepExit -gt 1) { throw "git grep failed with exit code $grepExit" }
    # -I leaves out the files git takes for binary (images, anything with a NUL byte). A second pass reads every file as
    # text and names the ones the first pass did not report. A value stored compressed or as UTF-16 is still not seen.
    $textHits = $hits
    $matched = @(& git grep -l -a -i -E @patternArgs $tree)
    $grepExit = $LASTEXITCODE
    if ($grepExit -gt 1) { throw "git grep failed with exit code $grepExit" }
    foreach ($file in $matched) {
        if (-not ($textHits | Where-Object { $_.StartsWith($file + ':', [StringComparison]::Ordinal) })) { $hits += "binary file: $file" }
    }
    $joined = '(' + ($privacyPatterns -join ')|(') + ')'
    $hits += @($paths | Where-Object { $_ -match $joined } | ForEach-Object { "path: $_" })
    if ($Message -match $joined) { $hits += 'message: -Message' }
    if ($hits.Count -gt 0) {
        Write-Host ($hits -join "`n")
        Fail "privacy check found $($hits.Count) hit(s); refs/heads/public was not changed."
    }

    # 4. The commit, with a fixed identity and the message from a UTF-8 file (no console code page in between).
    $msgFile = [IO.Path]::GetTempFileName()
    try {
        $text = $Message.Trim() + "`n`n" + $coAuthor + "`n"
        [IO.File]::WriteAllText($msgFile, $text, (New-Object System.Text.UTF8Encoding $false))
        $env:GIT_AUTHOR_NAME = $identityName
        $env:GIT_AUTHOR_EMAIL = $identityEmail
        $env:GIT_COMMITTER_NAME = $identityName
        $env:GIT_COMMITTER_EMAIL = $identityEmail
        $newCommit = (Invoke-Git -c i18n.commitEncoding=UTF-8 commit-tree $tree -p $oldPublic -F $msgFile).Trim()
    }
    finally {
        Remove-Item -LiteralPath $msgFile -Force -ErrorAction SilentlyContinue
        foreach ($v in 'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL') {
            Remove-Item -LiteralPath "Env:$v" -ErrorAction SilentlyContinue
        }
    }

    # 5. Move public (fails if it changed meanwhile).
    Invoke-Git update-ref -m 'publish-public.ps1' $publicRef $newCommit $oldPublic | Out-Null

    # 6. What changed and what to run next.
    Write-Host ''
    Write-Host "public: $oldPublic -> $newCommit"
    Invoke-Git diff --stat 'public~1' public | ForEach-Object { Write-Host $_ }

    & git rev-parse --verify --quiet 'refs/remotes/origin/main' | Out-Null
    if ($LASTEXITCODE -eq 0) {
        $originMain = (Invoke-Git rev-parse 'refs/remotes/origin/main').Trim()
        if ($originMain -ne $oldPublic) {
            Write-Host "Note: origin/main ($originMain) is not the previous public commit; run 'git fetch origin' and check before pushing." -ForegroundColor Yellow
        }
    }

    [xml]$props = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
    $version = ([string]$props.Project.PropertyGroup.Version).Trim()

    Write-Host ''
    Write-Host 'Nothing was pushed. To publish:'
    Write-Host '  git push origin public:main'
    Write-Host "To release $version (after CI is green; the tag must match <Version> in Directory.Build.props):"
    Write-Host "  git tag -a v$version public -m `"Tunnel $version`""
    Write-Host "  git push origin v$version"
    exit 0
}
catch {
    Write-Host "publish-public.ps1 failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
