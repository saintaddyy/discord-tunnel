# zapret strategy fixtures

Upstream text files from https://github.com/Flowseal/zapret-discord-youtube, saved byte-for-byte
(`Invoke-WebRequest -UseBasicParsing -OutFile` from `raw.githubusercontent.com`). No binaries
(no `bin\`, no release zip). These files are upstream's work under their license; each folder keeps a
copy of upstream `LICENSE.txt`.

Downloaded 2026-11-27.

| Folder | Upstream ref | Files |
|--------|--------------|-------|
| `1.10.4/` | tag `1.10.4` | 23 `*.bat` (22 strategies + `service.bat`), `lists/list-general.txt`, `utils/targets.txt`, `LICENSE.txt` |
| `zapret2-main/` | `main` at commit `c756d2eabd2cb089138e350d567f9b1581ae0276` (committed 2026-11-27T13:00:13Z) | 23 `*.bat` (22 strategies + `service.bat`), `lists/list-general.txt`, `utils/targets.txt`, `lua/blobs.lua`, `lua/zapret-lib.lua`, `lua/zapret-antidpi.lua`, `LICENSE.txt` |

Strategy count used by the fixture tests: 22 per folder.
