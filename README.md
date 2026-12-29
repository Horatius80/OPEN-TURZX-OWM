<p align="center"><img src="docs/images/logo.png" alt="Open-TURZX-OWM" width="400"></p>

<p align="center"><strong>English</strong> | <a href="README_CZ.md">Čeština</a> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/en/">User Guide</a></p>

# Open-TURZX-OWM

Independent GPL-3.0-or-later clean-room application for TURZX USB secondary displays on Windows. See `LICENSE` and `docs/THIRDPARTY.md`.

## How it all started

It all started with one empty field. Weather stopped working on the TURZX display because the data provider's server stopped responding. A small glitch, but when you get used to something every day, you miss it.

I only wanted to fix it. First came a small helper program that fed the app data from OpenWeather. It worked, and that should have been the end of it.

But one fix made me want the next. Weather moved straight into the app, then came languages, a custom theme editor, dark mode, AM/PM time and a single °C/°F switch. A small fix turned into a project I enjoy.

I do this because I like TURZX displays and I think they deserve a more modern app and more users. It is not meant to compete with the original. The original app and official support are at [turzx.com](https://turzx.com).

## Key features

- **13 languages** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) with live switching across the app, editor, and weather, plus Light / Dark / System UI themes.
- **Standalone Theme Studio** (`OpenTURZX.EditorApp`, `asInvoker`) with **layer groups** (fixed Background + up to 3 user layers), **per-object & per-layer lock/visibility**, **2-color gradients** for bars/rings/text, **2-step hardware-filtered data binding** with live sensor previews, grouped sample data, font subtype support, missing-font auto-install, undo/redo, and video/image backgrounds (landscape & portrait).
- **Extended hardware telemetry & System dashboard:** full **LibreHardwareMonitor + PawnIO** (`https://pawnio.eu`) integration with fast Splash-screen sensor warm-up — **per-core CPU** (load, clock, power, VID, CCD1/CCD2), **GPU** (Hot Spot, VRAM temp & clock, fan RPM/%, Video Engine), **motherboard** (VRM, PCH, all case/pump fans), **DDR5/RAM**, **SSD health**, **AIO coolers**, **PSU**, **Battery**, and anti-cheat-safe **ETW FPS** capture (DXGI MPO / DxgKrnl).
- **Rich weather engine:** **OpenWeatherMap** integration with **6 icon styles** (`monoOutline`, `monoFilled`, `colorOutline`, `colorFilled`, `classicColor`, and bundled `realistic` day/night icons), flexible icon-to-text alignment, global `°C`/`°F`, and 12h/24h formatting.
- **Experimental Desktop mode:** switches capable `0x1CBE` displays into Windows secondary-monitor mode (`Driver/TURZX_display_driver.*` + 20 s safety revert).

## Build & test (Windows, .NET 10)

```powershell
dotnet build OpenTurzx.sln -c Release
pwsh -NoProfile -File tools/test.ps1
```

## Theme Studio port: origin and SPDX policy

- Group A and B1 files are the owner's own work (attested: `docs/audits/themestudio-attestation.md`, `docs/audits/themestudio-provenance.md`), adapted under `GPL-3.0-or-later` with `SPDX-License-Identifier: GPL-3.0-or-later` headers.
- Group B2 routines were rewritten from specs (clean-room), not copied; Group C (decompiled vendor models) is excluded from the repo.
- Application code and UI contain no decompiled manufacturer code; `Driver/` holds the signed display driver package required by Windows for experimental Desktop mode.

## Credits

Project architect: **Rikhaartti**. Written with the help of **Claude Code** and **Antigravity**.

Protocol & display references: **[TurzxOpenSource](https://github.com/xushouzun/TurzxOpenSource)** by **xushouzun** (MIT — WinUSB transport reference; see docs/THIRDPARTY.md) and **[turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python)** (display model & resolution reference).

## Legal notice

This project is not affiliated with, endorsed or supported by the TURZX manufacturer. TURZX and related names and logos belong to their owners.

If you hold rights and have concerns about this project, please [open an issue](https://github.com/Horatius80/OPEN-TURZX-OWM/issues). We will gladly resolve them, including changing or removing the project.
