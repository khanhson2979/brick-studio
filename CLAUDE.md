# Brick Studio — repo notes for Claude

PC → TrimUI Brick Pro (NextUI, tg5040) stats display. See `README.md` (early milestone notes, kept locally only: `pcmon/PLAN-K-BASELINE.md`).

- **Renderer**: `pcmon/device/pcmon.c`, C, draws straight to `/dev/fb0` (1024×768, 32bpp). Built static aarch64 with `zig cc` via `pcmon/install.ps1`.
- **Theme engine**: `themes[]` in `pcmon/device/pcmon.c`; each theme has a palette + a `layout` (CARDS legacy, PLANK editorial). Theme order there MUST match the name arrays in `pcmon/pc/pcmon-agent.ps1` and `pcmon/tray/BrickStudio.cs`.
- **Host app**: `pcmon/tray/BrickStudio.cs` (tray + settings + fan control), agent `pcmon/pc/pcmon-agent.ps1`. Built with `pcmon/tray/build-tray.ps1`.

## Visual-QA gate (required for UI work)
Before finishing ANY theme, renderer, layout, font, animation or spacing change, run the gate and inspect the output — a green build is NOT visual acceptance:

```
visual-qa.cmd
```

It builds the production renderer as an offscreen host harness (`pcmon/device/qa.c`), renders every theme × every page × edge-case fixtures to `pcmon/build/qa/*.png`, asserts layout invariants from the real rasterised glyph ink (no clipping, ≥8px divider-to-text gap, no text overlap), and exits non-zero on any failure. Then OPEN `pcmon/build/qa/_contact-sheet.png` and the individual PNGs and look at them; use an independent reviewer for typography/hierarchy/spacing. Do not claim UI done without the passing matrix AND inspected captures. Fix shared layout primitives, never per-theme pixel offsets to hide a collision. See `.claude/skills/brick-visual-qa`.

## Hardware safety (RGB / fans / RAM)
Never write SMBus/I²C/SPD. RGB RAM stays locked; do not run OpenRGB with default detection. See `pcmon/lighting/M0-AUDIT.md` (local notes, not published). Fan control (`pcmon/tray/FanControl.cs`) always returns fans to automatic on exit and forces 100% at ≥90°C.
