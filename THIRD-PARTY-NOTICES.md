# Third-party notices

Tunnel's own code is licensed under the MIT License (see `LICENSE`). The components below keep their own licenses.

**Since 1.0.1, zapret is no longer redistributed inside `Tunnel.exe`.** `Tunnel.exe` contains only Tunnel's own code (and the
.NET runtime listed below). During Install / Repair it downloads the unmodified release archive
`zapret-discord-youtube-1.10.4.zip` directly from the upstream release
[Flowseal/zapret-discord-youtube 1.10.4](https://github.com/Flowseal/zapret-discord-youtube/releases/tag/1.10.4)
on github.com, accepts it only with the SHA-256 `291af673bd0238506f9548e0e94ca0abf244000f4c9a06960544fb01c5f97b34`
(approved by the project owner, built into `Tunnel.exe`), and unpacks it as is into `C:\ProgramData\Tunnel\zapret\1.10.4\`.
Tunnel does not modify these files and never runs the `.bat` files. The zapret files therefore come to the user's PC from
Flowseal's release under the licenses below, not from Tunnel's release (Tunnel 1.0.0 embedded the same archive).

**This file travels with `Tunnel.exe`** (same release page, same folder, same message): `Tunnel.exe` is a single file and
does not unpack any license text onto the PC, so this document is where the notices below reach the person who installs the
program, including the notices of the zapret files the installer downloads on their behalf.

**The 1.10.4 release zip contains no license files.** The license names below were taken from the upstream repositories
(checked 2026-11-27), not from the zip. Flowseal's `LICENSE.txt` (the MIT text with both copyright lines) is reproduced in
full at the end of this file; the GNU license texts are at https://www.gnu.org/licenses/lgpl-3.0.txt,
https://www.gnu.org/licenses/gpl-3.0.txt (the LGPL v3 is a set of additions to it) and
https://www.gnu.org/licenses/old-licenses/gpl-2.0.txt.

| Component | Files in the zip | License | Source and license text |
|---|---|---|---|
| zapret-discord-youtube (Flowseal) | `*.bat`, `lists\*`, `utils\*`, `bin\*.bin` | MIT License — Copyright (c) 2016-2026 bol-van, Copyright (c) 2024-2026 Flowseal | https://github.com/Flowseal/zapret-discord-youtube/blob/main/LICENSE.txt |
| zapret (bol-van) | `bin\winws.exe` | MIT License — Copyright (c) 2016-2024 bol-van | https://github.com/bol-van/zapret (`docs/LICENSE.txt`) |
| WinDivert (basil00) | `bin\WinDivert.dll`, `bin\WinDivert64.sys` | Dual-licensed, at your choice: GNU Lesser General Public License (LGPL) Version 3, or GNU General Public License (GPL) Version 2 | https://github.com/basil00/WinDivert (`LICENSE`); binaries shipped unmodified |
| Cygwin DLL | `bin\cygwin1.dll` | GNU Lesser General Public License version 3 or later (LGPLv3+) | https://cygwin.com/licensing.html, source: https://cygwin.com/git/ |

Flowseal's `LICENSE.txt` states that the binaries of bol-van's zapret and WinDivert are included unmodified, that their
copyright notices and licenses are retained, and that the corresponding source code is available at the URLs above. Tunnel
installs exactly that upstream archive, byte for byte (checked by SHA-256). The Cygwin row is not covered by Flowseal's `LICENSE.txt`; its license name comes from the
Cygwin project's licensing page.

## Built into Tunnel.exe and TunnelService.exe

| Component | License |
|---|---|
| .NET runtime, WPF, `Microsoft.Extensions.*`, `System.Management` (Microsoft, self-contained publish) | MIT License — https://github.com/dotnet/runtime/blob/main/LICENSE.TXT, https://github.com/dotnet/wpf/blob/main/LICENSE.TXT |

The Discord mod (`mod.zip`) contains only Tunnel's own code; `esbuild` and `jsdom` are build/test tools and are not shipped.

## License text: zapret-discord-youtube (Flowseal) and zapret (bol-van)

Upstream `LICENSE.txt` of Flowseal/zapret-discord-youtube at tag `1.10.4` (only the spaces at line ends are removed):

```text
MIT License

Copyright (c) 2016-2026 bol-van
Copyright (c) 2024-2026 Flowseal

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

This repository contains binary files originating from the project by bol-van,
available at: https://github.com/bol-van/zapret/ (licensed under the MIT License).

This repository also includes and depends on WinDivert
(https://github.com/basil00/WinDivert), which is licensed under your choice of:

1. The GNU Lesser General Public License (LGPL) Version 3, or
2. The GNU General Public License (GPL) Version 2.

Binary distributions of WinDivert are included in this project as-is, without modification.
The corresponding source code and license terms for WinDivert are available at
https://github.com/basil00/WinDivert.

---

To comply with the licenses of these projects:

1. The original copyright notices and licenses (above) are retained.
2. The use of WinDivert in this project is governed by its licensing terms (LGPLv3/GPLv2).
3. This repository provides only binary files and does not include the source code of
   the project by bol-van or modifications to WinDivert.
```

The copy in this repository's test data (`tests/fixtures/zapret/1.10.4/LICENSE.txt`) is byte-identical to upstream.
