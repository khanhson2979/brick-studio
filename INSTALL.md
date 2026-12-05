# Brick Studio — install guide

Shows this PC's numbers (CPU, GPU, memory, cooling, what is playing) on a TrimUI Brick Pro running NextUI.

## You need

* Windows 10 or 11, 64-bit. Nothing else has to be installed first.
* A TrimUI Brick Pro running NextUI, and a USB data cable.
* Optional: the PawnIO driver, for CPU temperature, motherboard fan speeds and fan curves (see below).

If you downloaded the package from a release page, check it first. The value printed must be the one in
`SHA256SUMS.txt`:

```
Get-FileHash .\BrickStudio-Setup-1.0.0.zip -Algorithm SHA256
```

The programs are not code-signed, so Windows SmartScreen may ask before it runs the setup.

## Install

1. Unzip the package anywhere and double-click **BrickStudio-Setup.cmd**. Choose **1** (Install / update) and
   confirm the Windows prompt.
2. Plug the Brick into the PC with a USB data cable and switch it on.
   If it was already plugged in, the installer has put the display app on it.
3. The **Brick Studio** window opens on **Device**. It tells you the one next step:
   *Connect the Brick* → *Install app* → *Choose a template*.
4. **Templates → PLAN K → Use on Brick.** The Brick now shows three screens; switch with **L / R**,
   or double-click a screen in **Studio**.
5. To change anything — titles, a wallpaper, a logo, which blocks are on which screen — use **Studio**, then
   **Apply to Brick**.

For CPU temperature, motherboard fan speeds and fan curves, install the PawnIO driver (`winget install namazso.PawnIO`)
and switch on **Settings > Full sensor access**. Brick Studio does not install the driver itself. Without it,
expect those readings to stay empty (not tried on a PC without the driver).

Closing the window keeps everything running. The tray icon (three stripes) opens it again; **Exit** in its
menu stops the program and hands every fan back to automatic.

## Update

Run the newer **BrickStudio-Setup.cmd** and choose **1**. Your themes, pictures and settings in
`%APPDATA%\BrickStudio` are not touched. The previous program files are kept in
`C:\Program Files\Brick Studio\previous`.

## Go back to the previous version

Tray icon → Exit. As administrator, copy everything from `C:\Program Files\Brick Studio\previous` into
`C:\Program Files\Brick Studio`. Start Brick Studio, open **Device** and press **Repair**.

## Uninstall

**BrickStudio-Setup.cmd → 2.** It asks separately whether to remove the app from the Brick and whether to delete
your themes and settings (default: keep).

## What it does to the Brick

Only the folder `/mnt/SDCARD/Tools/tg5040/BrickStudio.pak` is written. No firmware, no system files.

## Safety

* Memory (RAM) lighting is never touched; the program does not write to the memory modules' bus.
* Fan control is optional. Fans return to automatic when the program exits, run at 100 % from 90 °C, and
  motherboard fans never go below 20 %.
* "Claude usage" reads the Claude Code sign-in on this PC and sends it only to api.anthropic.com.
* "Now playing" reads the title Windows reports; no audio is captured.

## Build the package (developers)

```
powershell -ExecutionPolicy Bypass -File pcmon\tray\build-tray.ps1
powershell -ExecutionPolicy Bypass -File pcmon\install.ps1        # device build (needs the Brick)
visual-qa.cmd
powershell -ExecutionPolicy Bypass -File pcmon\package.ps1         # writes dist\BrickStudio-Setup.zip
```
