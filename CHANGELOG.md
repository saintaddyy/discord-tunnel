# Changelog

All notable changes to Tunnel. Versions follow [Semantic Versioning](https://semver.org/).

## [1.0.1] — 2026-11-28

`Tunnel.exe` no longer carries zapret: it contains only Tunnel's own code. Antivirus engines flagged the installer itself
because of the bundled WinDivert driver, and code signing (SignPath Foundation) signs only the project's own binaries.

### Changed

- **The installer downloads zapret during the install** (internet required): `zapret-discord-youtube-1.10.4.zip` from
  Flowseal's official GitHub release, the new step "Downloading zapret…" with progress. The zip is accepted only with the
  SHA-256 built into `Tunnel.exe` at build time (taken from `approved-versions.json`, so a later change of the online list
  cannot change what an installer accepts), unpacked with the updater's safe extractor and checked like an update
  (required files, `WinDivert64.sys` signature, a supported strategy), all inside the Defender-excluded zapret folder. The
  download comes before the old service is stopped: a Repair without internet leaves the existing install running.
- **Repair** downloads nothing while the installed version still has every file unchanged (a `tunnel-files.sha256` manifest
  is written next to them) and passes the same check; "zapret files are missing" recovery downloads them again.
- Download errors (no internet, GitHub unreachable, timeouts: 15 s to connect, 30 s for an answer, 30 s without data, 10 min
  in total) say so plainly, with the address in the details. The error page offers **Try again** and **Choose a downloaded
  archive…**: a zip downloaded by hand when GitHub is blocked, accepted only with the same SHA-256.
- `build/package.ps1` embeds `zapret.version` and `zapret.sha256` instead of the zip; `build/fetch-zapret.ps1` still checks
  at build time that the pinned release exists and has the approved hash, so CI fails on a mismatch.
- The updater's download code is shared with the installer (`ReleaseDownload`); the service and the updater behave as before.
- Mod and app version 1.0.1.

### Docs

- `PRIVACY.md` (privacy policy, now also listing the install-time download from github.com) and the **Code signing policy**
  section in the READMEs (SignPath Foundation application).
- README: internet is needed for the install, new FAQ "Could not download zapret from GitHub". THIRD-PARTY-NOTICES: zapret is
  no longer redistributed inside `Tunnel.exe`; it is downloaded from the upstream release.

## [1.0.0] — 2026-11-28

First version. Built and covered by automated tests. So far it has been installed and run on one PC only (the author's
own, Windows 11); the full manual check on a VM or a spare PC is not finished yet,
and nothing has been checked on other machines, on Windows 10, with a standard account or with third-party antivirus.

### Added

- **TunnelService** (`TunnelService`, display name "Tunnel for Discord", LocalSystem, automatic start, restart on failure):
  runs Flowseal's zapret for Discord only, and only while Discord (Stable, PTB, Canary) is running; stops it 10 s after
  the last Discord process exits. `winws.exe` runs in a kill-on-close Job Object; leftover `WinDivert` is stopped.
- Strategy parser for both zapret dialects (`winws` and `winws2`) with a Discord-only transformation; unknown formats are
  marked unsupported, never guessed. Flowseal's `.bat` files are never run.
- **Auto** strategy probe (checks run from inside Discord when it is running), failover after three failed HTTPS checks
  in a row or more than 10 s without voice (at most 3 switches in 10 minutes), conflict detection with "Stop it" for
  other zapret / GoodbyeDPI installs.
- zapret updates from Flowseal releases, only for owner-approved versions with a matching SHA-256, a signed
  `WinDivert64.sys` and at least one supported strategy; rollback when a new version fails and the old one works.
  The approved list is read from this repository's `approved-versions.json` on `main`. "Updates are not set up"
  (`update.state = "notConfigured"`) applies only to builds made before that address was set.
- Discord mod: call plate above the call buttons, shield next to the mic with the full panel, Discord's look and themes,
  Russian and English; re-injected by the service after Discord updates.
- `Tunnel.exe`: single-file WPF installer (Discord flavours, optional Defender exclusion for the zapret folder only),
  control window without admin rights (status, on/off, diagnostics), Repair and Uninstall.
- Control channel over the named pipe `\\.\pipe\Tunnel` with an ACL, a client check and a fixed command set; locked
  `%ProgramData%\Tunnel` folder.
- Diagnostics zip on the Desktop.
- Releases are built by GitHub Actions: CI builds and tests every push and pull request; a `v*` tag that matches the
  app version runs `build/package.ps1` and publishes `Tunnel.exe`, its SHA-256 and `THIRD-PARTY-NOTICES.md` with a build
  provenance attestation.

### Fixed (2026-11-27 – 2026-11-28, after the final review)

- The service is registered through the Service Control Manager API instead of `sc.exe`.
- Service display name is "Tunnel for Discord": plain "Tunnel" collides with Windows' `tunnel.sys` driver key
  (error 1078).
- A failed install or uninstall step keeps and shows its reason (error details in the install and uninstall views);
  the install log is written only into a folder emptied in the same run, never through a link.
- Call plate layout: label on the left and the controls next to the status, the strategy dropdown fills the plate like
  Discord's call buttons, the plate keeps its width in any parent and stays compact on the narrowest sidebar;
  "service not running" fits on the plate in a 240 px sidebar.
- Panel: long strategy names wrap, the focus ring of the first and last strategy row is not clipped, the row at the
  bottom edge of the list fades out instead of being cut in half, the scrollbar thumb and the dropdown hover outline
  are visible in the dark theme, the Russian failover title ("Автопереключение стратегии") fits on one line.
- Toasts sit at the top centre, clear of the chat input, and error toasts carry a red failure mark; the floating
  fallback button sits above Discord's user panel instead of on top of it.
