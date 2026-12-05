# Third-party parts

Brick Studio itself is MIT-licensed (see [LICENSE](LICENSE)). It stands on other people's work. This page lists
every part that is not mine, where it comes from and under which licence it is passed on.

No brand logos, game artwork, wallpapers, sounds or videos are part of this repository or of the setup package.
Pictures you put on your own Brick stay on your PC and your Brick; make sure you may use them.

## In this repository

| Part | Author | Licence | Notes |
|---|---|---|---|
| Space Mono (text on the Brick) | The Space Mono Project Authors | SIL OFL 1.1, `fonts/OFL-SpaceMono.txt` | rasterised into `fonts.bin` |
| Orbitron (headings on the Brick) | The Orbitron Project Authors | SIL OFL 1.1, `fonts/OFL.txt` | rasterised into `fonts.bin` |
| Stalinist One (source of the big digits) | Alexey Maslov, Jovanny Lemonad | SIL OFL 1.1, `fonts/OFL-StalinistOne.txt` | the digits on the Brick are derived from it: rasterised, narrowed and slanted 8 degrees |
| Inter 400/500/600 (application text) | The Inter Project Authors | SIL OFL 1.1, `pcmon/tray/uifonts/OFL.txt` | latin subset, unmodified |
| Space Grotesk 500/600 (application headings) | The Space Grotesk Project Authors | SIL OFL 1.1, same file | latin subset, unmodified |
| IBM Plex Mono 400/500 (application numbers) | IBM Corp. | SIL OFL 1.1, same file | latin subset, unmodified |
| Lucide icons (44) | Lucide Contributors; portions Cole Bemis (Feather) | ISC; Feather portions MIT | SVG paths converted to WPF path data in `pcmon/tray/LucideIcons.cs` |

The pictures in `docs/images` are drawn by this project's own renderer and application from sample data, with
the fonts above.

## Not in the repository, shipped in the setup package

| Part | Source | Licence | What the package carries |
|---|---|---|---|
| LibreHardwareMonitorLib 0.9.6 | github.com/LibreHardwareMonitor/LibreHardwareMonitor | MPL-2.0 | unmodified binary; source at the address on the left |
| PawnIO modules inside LibreHardwareMonitorLib | github.com/namazso/PawnIO.Modules | LGPL-2.1 | `licenses/LGPL-2.1.txt`; source at the address on the left |
| DiskInfoToolkit, RAMSPDToolkit-NDD, BlackSharp.Core | github.com/Blacktempel | MPL-2.0 | unmodified binaries loaded by LibreHardwareMonitorLib; source at the address on the left |
| HidSharp 2.6.4 | nuget.org/packages/HidSharp | Apache-2.0, Copyright 2010-2025 James F. Bellinger | `licenses/Apache-2.0.txt` |
| Microsoft.Bcl.* and System.* compatibility libraries | github.com/dotnet/runtime | MIT, Copyright (c) .NET Foundation and Contributors | `licenses/MIT-dotnet.txt` |
| adb.exe, AdbWinApi.dll, AdbWinUsbApi.dll (Android platform-tools) | android.googlesource.com | Apache-2.0, Copyright (c) The Android Open Source Project | `tools/platform-tools/NOTICE.txt`, `licenses/Apache-2.0.txt` |

The text of the Mozilla Public License 2.0 is at https://mozilla.org/MPL/2.0/.

The memory-module toolkit (RAMSPDToolkit) is shipped because the sensor library loads it. Brick Studio keeps
memory sensors switched off and never writes to the memory modules' bus.

## Used on the PC, not shipped

| Part | Why |
|---|---|
| PawnIO driver (namazso) | LibreHardwareMonitorLib reads CPU temperature and motherboard fans through it. Install it yourself; see [INSTALL.md](INSTALL.md). |
| `nvidia-smi` | Comes with the NVIDIA driver. Brick Studio reads graphics card numbers from it. |
| Zig | Cross-compiles the renderer when you build from source. |

## Names

TrimUI, NextUI, NVIDIA, Windows, Claude and other product names belong to their owners. Brick Studio is an
independent personal project. It is not affiliated with or endorsed by any of them.
