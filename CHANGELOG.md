# Changelog

## 1.0.1

* Fixed: after the Brick's cable was unplugged and plugged back in, the Brick stayed on "Waiting for PC" and
  **Check again** on the Device page did not find it. The adb server on Windows does not always notice a device
  that returns. Brick Studio now restarts that server when Windows has the device on USB and adb lists nothing;
  it leaves the server alone while any other device is listed.

## 1.0.0

First public release.

Brick Studio turns a TrimUI Brick Pro running NextUI into a live stats display for a Windows PC, over one USB cable.

### In this release

* Live readings once a second: CPU, graphics card (NVIDIA), memory, drives, network, uptime, clock.
* The PLAN K theme with three screens (system, cooling, media) and eight classic dashboards.
* Studio, the theme editor: blocks per screen, order, titles, wallpapers and logos, colours. The preview is the
  same renderer that runs on the Brick.
* Screen changes from the Brick (L / R), by rotation, or by double-clicking a screen in Studio. Seven transitions:
  Depth, Slide, Fade, Zoom, Sweep, Panels, Glitch.
* One setup file that installs, updates and uninstalls. Themes and settings survive an update.

### Experimental

These work on the one setup they were built on and have not been tried elsewhere: fan curves, the Brick's LEDs,
the pump and coolant block (Aquacomputer D5 Next), GIF and video layers, now playing, Claude usage, the custom
block, the power estimate, your own font for the big numbers.

### Good to know

* Windows 10 or 11, 64-bit. A Brick Pro on NextUI. A USB data cable.
* CPU temperature, motherboard fan speeds and fan curves need the PawnIO driver (`winget install namazso.PawnIO`)
  and Settings > Full sensor access. Brick Studio does not install the driver.
* Graphics card readings need an NVIDIA card.
* The programs are not code-signed. Check the download against `SHA256SUMS.txt`:
  `Get-FileHash .\BrickStudio-Setup-1.0.0.zip -Algorithm SHA256`
* Built and tested on one PC and one Brick. Not yet tried on a freshly installed Windows.

### Files

* `BrickStudio-Setup-1.0.0.zip`: the setup package. Unzip, run `BrickStudio-Setup.cmd`, choose 1.
* `SHA256SUMS.txt`: its SHA-256.
