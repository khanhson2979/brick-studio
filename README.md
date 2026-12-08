**English** · [Tiếng Việt](README.vi.md)

![Brick Studio. Small screen. Bigger purpose.](docs/images/banner.png)

# Brick Studio

**Small screen. Bigger purpose.**

A customizable PC companion for the TrimUI Brick Pro.

The Brick was made for gaming. I wanted it to do a little more.

Brick Studio turns a handheld gaming device into a dedicated desktop companion — displaying real-time PC
telemetry, system information, and custom visuals through a USB connection.

Built around personal taste, practical use, and the freedom to make hardware your own.

A project by PLAN K.

### What's inside

* Real-time PC hardware monitoring
* USB-connected desktop companion
* Custom themes and wallpapers
* Personalized system layouts
* Windows companion application

## Screens

A short video of it running: [Instagram](https://www.instagram.com/reel/DgkqQvUpPte/).

On the Brick. Three screens of the PLAN K theme, drawn by the renderer that runs on the device, with sample data.

![The three PLAN K screens: system, cooling, media](docs/images/screens.png)

On the PC. The Windows application, opened on sample data.

![Studio: the theme editor](docs/images/app-studio.png)

![Templates: PLAN K and the classic dashboards](docs/images/app-templates.png)

![Fans: a temperature-to-speed curve](docs/images/app-fans.png)

## Supported hardware and features

| | |
|---|---|
| Device | TrimUI Brick Pro (tg5040, 1024 x 768) running [NextUI](https://github.com/LoveRetro/NextUI). The original Brick shares the platform and resolution; it is untested |
| PC | Windows 10 or 11, 64-bit. .NET Framework 4.7.2 or later, which Windows already has |
| Connection | One USB data cable. No network, no account |
| Graphics card readings | NVIDIA cards, through the driver's own `nvidia-smi` |
| CPU temperature, motherboard fans | Any board LibreHardwareMonitor can read. Needs administrator rights and the PawnIO driver |
| Pump and coolant | Aquacomputer D5 Next |

Everything here was built and tested on one desktop PC (Windows 10, Intel processor, NVIDIA card) and one Brick.
Other setups are untested. Tell me how it goes.

**Stable.** I use these every day.

* Live readings once a second: CPU, graphics card, memory, drives, network, uptime, clock.
* The PLAN K theme with three screens, and eight classic dashboards in their own colours.
* Studio: choose the blocks on each screen, their order and titles, a wallpaper or logo per screen, an accent colour.
* Screen changes: L / R on the Brick, automatic rotation, or a double-click on a screen in Studio. Seven transitions.
* A waiting screen when the PC is silent, and a countdown when Windows shuts down.
* Installer, updater and uninstaller in one file. Starts with Windows, lives in the tray.

**Experimental.** These work on my setup. Each leans on one specific piece of hardware, firmware or online
service, and nobody else has tried them yet.

* Fan curves for motherboard and graphics card fans.
* The Brick's LEDs: colour, effect, brightness.
* Pump and coolant block (one pump model).
* GIF and video layers in a theme.
* Now playing: title and artist from the Windows media session.
* Claude usage block.
* Custom block: your own numbers from any address that answers with JSON.
* Whole-PC power estimate.
* Your own font for the big numbers.

![Eight classic dashboards](docs/images/themes.png)

![Seven screen transitions, each caught half-way](docs/images/transitions.png)

## Download and installation

1. Get `BrickStudio-Setup-<version>.zip` and `SHA256SUMS.txt` from the [latest release](../../releases/latest).
2. Check the download. The two values must match.

   ```powershell
   Get-FileHash .\BrickStudio-Setup-1.0.1.zip -Algorithm SHA256
   Get-Content .\SHA256SUMS.txt
   ```

3. Unzip it anywhere. Double-click **BrickStudio-Setup.cmd**, choose **1** (Install / update) and confirm the
   Windows prompt.
4. Optional, for CPU temperature, motherboard fan speeds and fan curves: install the PawnIO driver, then switch on
   **Settings > Full sensor access**.

   ```powershell
   winget install namazso.PawnIO
   ```

The programs are not code-signed. Windows SmartScreen may ask before it runs the setup; that is why the checksum
is there.

Updating, going back a version and uninstalling are in [INSTALL.md](INSTALL.md). Your themes and settings live in
`%APPDATA%\BrickStudio` and survive an update.

## TrimUI device setup

1. The Brick must run NextUI. Brick Studio does not install or change firmware.
2. Plug the Brick into the PC with a USB data cable and switch it on.
3. Open **Brick Studio**. The **Device** page shows the one next step: *Connect the Brick*, then *Install app*,
   then *Choose a template*.
4. **Templates > PLAN K > Use on Brick.** The Brick now shows its first screen.

On the Brick: **L / R** changes screen, **A** changes colour, **B** closes the display and returns to NextUI.
The display app sits under **Tools > BrickStudio** and can be opened from there. Settings has a switch to open it
whenever the Brick is plugged in.

Only one folder on the SD card is written: `/mnt/SDCARD/Tools/tg5040/BrickStudio.pak`. No firmware, no system files.

## Theme customization

Start in **Templates**. Pick PLAN K or a classic dashboard, then **Use on Brick** or **Customize**.

In **Studio**:

* Switch blocks on and off per screen, drag them into order, rename their titles.
* Drop a picture onto the window, or paste it with Ctrl+V, to use it as a wallpaper or a logo. Each screen can
  have its own wallpaper. A picture is never squeezed: it keeps its proportions or fills its box by cropping.
* Set the canvas colour and an accent colour, or choose one of the nine palettes.
* Click the empty canvas for the theme's own settings: rotation between screens, and the transition
  (Depth, Slide, Fade, Zoom, Sweep, Panels, Glitch, or a different one each time).
* The preview is the real renderer. Switch it between sample data and this PC's live telemetry.
* **Apply to Brick** sends the theme over USB.

A theme is a plain text file. Nothing in it is executed.

## Troubleshooting

| What you see | What to do |
|---|---|
| The Device page says the Brick is not connected | Use a data cable, not a charge-only one. Switch the Brick on and leave it in the NextUI menu. |
| The Brick shows "Waiting for PC" | Brick Studio is not running on the PC. Open it from the Start menu or the tray icon (three stripes). |
| CPU temperature shows `--` | Install PawnIO and switch on Settings > Full sensor access. It needs Start with Windows and the installed version. |
| No graphics card numbers | Only NVIDIA cards are read. |
| The Fans page lists no fans | Same two steps as for CPU temperature. Close other fan programs; the page tells you when one is running. |
| Device says the app on the Brick is out of date | Press **Update app** on the Device page. Your themes stay. |
| The Brick's battery drops while it is plugged in | A PC USB port charges slowly while the display is on. Use a powered port or charge it from a wall charger now and then. |
| Something else | Device > Diagnostics > Copy gives a report made for sharing: computer name, serial number and what is playing are hidden in it. |

## Known limitations

* Windows only. One device: the Brick Pro on NextUI. Stock firmware is not supported. The original Brick is untested.
* Tested on one PC and one Brick.
* USB only. The Brick has to stay plugged in.
* Graphics card readings need an NVIDIA card.
* CPU temperature, motherboard fans and fan curves need administrator rights and the PawnIO driver, which Brick
  Studio does not install.
* Power is an estimate, not a measurement. Power supplies and smart plugs are not read.
* No charge limit for the Brick: its firmware offers none.
* The window does not show a version number yet. The version is the one in the name of the zip you installed.
* The application is in English only.

## Third-party dependencies and acknowledgments

Brick Studio would not exist without:

* [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) for sensors and fan control.
* [PawnIO](https://pawnio.eu), the driver LibreHardwareMonitor reads low-level sensors through.
* Android platform-tools (`adb`) for the USB link.
* [NextUI](https://github.com/LoveRetro/NextUI), the firmware that makes the Brick open enough to do this.
* Space Mono, Orbitron, Stalinist One, Inter, Space Grotesk and IBM Plex Mono, all under the SIL Open Font License,
  and the Lucide icons.

Licences, sources and what the setup package carries: [THIRD_PARTY_ASSETS.md](THIRD_PARTY_ASSETS.md).
How it works, safety notes and building from source: [docs/TECHNICAL.md](docs/TECHNICAL.md).

## License and credits

MIT. See [LICENSE](LICENSE).

Designed and built by PLAN K. This is an independent personal project. It is not affiliated with TrimUI, NextUI
or any hardware maker.

## PLAN K

### Why I built this

Not every piece of hardware needs to serve its original purpose.

Sometimes, the interesting part is finding out what else it can become.

That's what Brick Studio is about.

Designed, built, and shared by PLAN K.

[khanhsson.com](https://khanhsson.com) · [Instagram @plank.byks](https://www.instagram.com/plank.byks/)
