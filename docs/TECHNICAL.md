# Brick Studio: how it works, safety, build

For installing and using the program, start with the [README](../README.md).

## How it works

```
BrickStudio.exe (tray + window, C#/WPF) ──► pcmon-agent.ps1 ──► adb forward (127.0.0.1) ──► pcmon.elf on the Brick
   sensors through LibreHardwareMonitorLib        one text line per second                  draws to /dev/fb0
```

* Data flows one way, PC to Brick. The Brick app only parses numbers and short strings. "Show this screen" is
  one such value (`go=<number>:<screen 0-7>`); the agent passes on nothing else from the request file.
* With no data from the PC the Brick shows a waiting screen. When Windows shuts down, the PC sends one last line and
  the Brick counts down, then closes its display and returns to its own menu.
* A theme is a plain text scene file (`scene.txt`); nothing in it is executed. A theme with several screens can
  change screen by itself (Studio: click the empty canvas, Rotation), with L / R on the Brick, or from the PC:
  double-click a screen in Studio's screen strip and the Brick shows it. How one screen gives way to the next is
  chosen per theme (click the empty canvas, Transition): Depth, Slide, Fade, Zoom, Sweep, Panels, Glitch, or a
  different one each time, lasting 0.2 to 1.2 s. The Preview button plays it in the editor.
* The same C renderer is built for the Brick and for the PC, so the Studio preview is the real output.

## Where the numbers come from

| Reading | Source | Needs |
|---|---|---|
| CPU load and clock, memory, drives, network, uptime | Windows performance counters and WMI | nothing |
| Graphics card load, temperature, power, memory, fan | `nvidia-smi` | an NVIDIA card and its driver |
| CPU temperature and power, motherboard fan speeds, fan control | LibreHardwareMonitorLib | Settings > Full sensor access (administrator) and the PawnIO driver |
| Pump speed, coolant temperature, flow | Aquacomputer D5 Next over USB HID, read-only | that pump |
| What is playing | the Windows media session (title, artist, player) | nothing; no audio is captured |
| Claude usage | the Claude Code sign-in on this PC, sent only to api.anthropic.com | switched on in Settings |
| Custom block | one GET to an address you type | switched on in Settings |

## Repository layout

| Path | Contents |
|---|---|
| `pcmon/tray/` | The Windows program (`BrickStudio.cs` tray and startup, `Studio*.cs` the window, `FanControl.cs`, `Sensors.cs`) |
| `pcmon/pc/pcmon-agent.ps1` | Collects the numbers and sends them to the Brick |
| `pcmon/device/` | The renderer (`pcmon.c`, `scene.inc`), the PC preview host (`scenehost.c`), the QA harness (`qa.c`) |
| `pcmon/tools/` | `visual-qa.ps1` (render matrix and layout checks), `fetch-ui-assets.ps1` (editor fonts and icons), `readme-images.ps1` (the pictures in `docs/images`, from sample data), `export-github.ps1` (makes the copy that is safe to publish and searches it for anything private) |
| `fonts/` | Fonts rasterised into `fonts.bin` for the Brick (all SIL OFL) |
| `licenses/` | Licence texts of the libraries shipped in the setup package |
| `docs/` | This page and the README's pictures |
| `BrickStudio-Setup.cmd` | Installer / updater / uninstaller |

## Build

Windows 10 or 11. No Visual Studio or .NET SDK is needed; the C# compiler that ships with Windows is used.

1. `winget install LibreHardwareMonitor.LibreHardwareMonitor` (the sensor library is taken from it).
2. Put a Zig toolchain in `tools\` (any folder under it that contains `zig.exe`) - it cross-compiles the renderer.
3. Put Android platform-tools in `tools\platform-tools\` (`adb.exe`).

```
powershell -ExecutionPolicy Bypass -File pcmon\tray\build-tray.ps1     # BrickStudio.exe and the preview host
powershell -ExecutionPolicy Bypass -File pcmon\install.ps1             # renderer for the Brick; copies it over USB
visual-qa.cmd                                                          # every theme x page, layout checks, PNGs
powershell -ExecutionPolicy Bypass -File pcmon\package.ps1             # dist\BrickStudio-Setup.zip
powershell -ExecutionPolicy Bypass -File pcmon\package.ps1 -Version 1.0.0   # the same, named for a release, with SHA256SUMS.txt
```

`visual-qa.cmd` must pass, and its captures in `pcmon\build\qa` must be looked at, before a renderer or layout
change is called done.

The big numbers are derived from Stalinist One, fitted into a fixed box by `pcmon\pc\gen-font.ps1`. Any other
font can take its place without rebuilding: Settings > Font for the big numbers takes a `.ttf` or `.otf` from the
PC, fits it to the same box and sends it to the Brick. The dashboard was designed around
[Corporation Games](https://www.dafont.com/corporation-games.font) by Chequered Ink, which is free for personal
use only and therefore not included; download it yourself and pick it there to get that look.

## Power

The CPU and GPU blocks show the watts the hardware itself reports. A Power block (Studio: + > PLAN K blocks >
Power) shows the whole PC's draw with the measured parts under it; without that block on the screen the header
carries the figure as `est 412 W`. That figure is an estimate, not a reading: processor + graphics + cooler as measured,
plus a fixed allowance for everything without a sensor (board, memory, drives, fans, USB), divided by the
power supply's efficiency. Both values are in Settings > Power; set them against a wall meter if you have one.
Without full sensor access the processor reports no power and no total is sent. A power supply or smart plug
that reports real watts is not read yet.

## Red numbers

A reading in its danger zone turns red wherever it is shown - in the built-in blocks and in Studio widgets:
processor from 90 °C, graphics from 85 °C, coolant from 45 °C, and load, memory, graphics memory and drives
from 90 %.

## Custom block (your own numbers)

One block - a big number and label/value rows (three fit the standard block, up to five when the block is made taller in free placement) - can be filled from any address that answers with
JSON: a home server, an energy meter, a weather station. Type the address and say which values to show in
Settings > Custom block > Set up, then add the block in Studio (+ > PLAN K blocks > Custom block). What you type
is saved to `%APPDATA%\BrickStudio\custom-block.json`; the file can also be written by hand
([custom-block.example.json](../custom-block.example.json) shows every key) and is read again whenever it changes.

| Key | Meaning |
|---|---|
| `title`, `subtitle` | Heading and the small text beside it |
| `url`, `every_seconds`, `headers` | Where to ask (http/https, GET only), how often (30 s or more), optional request headers |
| `value` | `path` of the big number, `decimals` (0-2), `unit`, `unit_before` |
| `rows` | Up to five of `label`, `path`, `format` (a .NET number format such as `$0.00` or `#,0`) |
| `updated` | Optional: `path` of a Unix time in the answer and `stale_minutes`; older data is marked on the Brick |

Paths: `a.b`, `list[0]`, `list[-1]`, `list[key]` (first entry whose `key` is true), `list[key=value]`.
The setup file stays on your PC and is not part of this repository; headers in it are never logged or shown.
`BrickStudio.exe --custom-block-test <setup.json> <out.txt>` makes one request and writes what the Brick would get.

## Diagnostics

`BrickStudio.exe --dump-sensors <file>` writes every sensor and controllable fan the library finds on this PC -
attach it to a bug report about missing readings. It names your hardware (board, drives, graphics card); read it
before posting it in public. The text behind Device > Diagnostics > Copy is made for sharing: the computer name,
what is playing, the custom block and the Brick's serial number are hidden or shortened in it.

## Safety

* Fans are only touched while a curve is switched on. They return to automatic when the program exits, run at
  100 % from 90 °C, and motherboard fans never go below 20 %. The Fans page warns when another fan program
  (Armoury Crate Fan Xpert, MSI Afterburner, Fan Control, ...) is running; it never closes one on its own.
* Dropped or pasted media is data only: it is checked to be a picture, GIF or video by its first bytes, size-limited
  and never executed. When the program runs as administrator (full sensor access), Windows does not deliver drags
  to its window; a helper at normal rights lays an invisible window over Brick Studio while something is being
  dragged onto it, takes the drop and hands the saved file over.
* The custom block only reads: one GET to the address you gave it, a few values picked out, nothing in the answer
  executed. The picked values go to the Brick and into the two small status files the program rewrites every
  second (`sensors.txt`, `lastframe.txt` in `%APPDATA%\BrickStudio`); the rest of the answer is dropped. When
  numbers stop arriving the block says so instead of showing old ones as current.
* Memory (RAM) lighting is never touched; the program does not write to the memory modules' bus.
* On the Brick only `/mnt/SDCARD/Tools/tg5040/BrickStudio.pak` is written. The LED colour, effect and brightness settings use the LED
  driver's own runtime files and put them back when the display closes.
* A charge limit for the Brick is not offered: the firmware exposes none.
