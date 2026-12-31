<p align="center"><img src="docs/images/social-preview.png" alt="Open-TURZX-OWM" width="1280"></p>

<p align="center"><strong>English</strong> | <a href="README_CZ.md">Čeština</a> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/en/">User Guide</a></p>

# Open-TURZX-OWM

> **OWM = Open Weather Metrics**

Independent GPL-3.0-or-later clean-room application for TURZX USB secondary displays on Windows. See `LICENSE` and `docs/THIRDPARTY.md`.

## How it all started

It all started with one empty field. Weather stopped working on the TURZX display because the data provider's server stopped responding. A small glitch, but when you get used to something every day, you miss it.

I only wanted to fix it. First came a small helper program that fed the app data from OpenWeather. It worked, and that should have been the end of it.

But one fix made me want the next. Weather moved straight into the app, then came languages, a custom theme editor, dark mode, AM/PM time and a single °C/°F switch. A small fix turned into a project I enjoy.

I do this because I like TURZX displays and I think they deserve a more modern app and more users. It is not meant to compete with the original. The original app and official support are at [turzx.com](https://turzx.com).

## Key features

- **13 languages** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) with live switching across the app, editor, and weather, plus Light / Dark / System UI themes.
- **Smooth 4 FPS display rendering & atomic `LOADING …` startup:** 250 ms (4 FPS) live display pacing with a global **Display FPS (`1 FPS / 4 FPS`)** slider (automatic 1 FPS limit on hardware-constrained panels), dynamically scaled **Open-TURZX-OWM logo** above localized `LOADING …` across all 13 languages until all sensors & weather are ready, and ~1 % CPU footprint.
- **Pre-Logon & Lock-Screen Standby Service (`OpenTURZX.BootService`):** automatically enabled with **Auto Start** (optional one-time UAC, graceful fallback if declined) — displays a discreet 3 %-brightness **logo + live clock & date** before Windows logon and on `Win+L` lock screen and after sign-out, with clean multi-user USB handoff, Windows 11 ARSO support, and automatic self-cleanup if the portable folder is removed.
- **Standalone Theme Studio** (`OpenTURZX.EditorApp`, `asInvoker`) with **analog needle gauges** (12 built-in vector styles + custom PNG, optional subordinate dial with 4 background styles & 4 tick styles, shared thresholds, editable `MAX value` with dynamic unit in Data Binding for all numeric gauges), **layer groups**, **per-object & per-layer lock/visibility**, **2-color gradients**, **2-step hardware-filtered data binding**, unified **`.openturzx`** save/export (backward-compatible import for `.otheme`/`.zip`/`.turtheme`), and `.turtheme` export with a loss-confirmation dialog.
- **Extended hardware telemetry & System dashboard:** full **LibreHardwareMonitor + PawnIO** (`https://pawnio.eu`) integration with 100 % stress-load-resilient polling (`AboveNormal` priority, verified with OCCT), selectable whole-CPU temperature modes (**Tctl/Tdie**, **Die average**, **Core/CCD Max**), **per-core CPU**, **GPU** (Hot Spot, VRAM, Video Engine), **motherboard** (VRM, PCH, fans), **DDR5/RAM**, **SSD health**, **AIO/PSU/Battery**, and anti-cheat-safe **ETW FPS** capture.
- **Rich weather, 3-day forecast & Moon Phase engine:** **OpenWeatherMap** A1+A2 integration (temperature, feels like, min/max, humidity, pressure, cloudiness, visibility, wind & gust, sunrise/sunset, rain, demand-driven **3-day forecast** in row/column templates, **AQI & PM2.5**, custom `{token}` format templates incl. localized `{feelsLabel}`) + **offline astronomical Moon Phase** (`icon` / `text` / `icon+text` in all **6 styles** including 31-day `realistic` icons), and **dynamic color thresholds** (`warn` / `crit`) for bars and rings.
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

Protocol, design & asset credits:
- **[TurzxOpenSource](https://github.com/xushouzun/TurzxOpenSource)** by **xushouzun** (MIT — WinUSB transport reference; see `docs/THIRDPARTY.md`) and **TURZX** (inspiration and base artwork reference for the optional `2Future_HUD` theme in the separate Themes Pack).
- **[turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python)** by **mathoudebine** — display model & resolution reference.
- **[SilverAzide/Gadgets](https://github.com/SilverAzide/Gadgets)** — Rainmeter sidebar aesthetic inspiration for the optional `SilverGadgets` 1920×480 theme in the separate Themes Pack.
- **Presto-X** — realistic lunar phase icon set (31-day cycle) used for the `realistic` moon phase style.
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** & **[PawnIO](https://pawnio.eu)** — hardware sensor telemetry foundation.
- **[OpenWeatherMap](https://openweathermap.org/)** — current weather, 3-day forecast, and air quality (AQI/PM2.5) APIs.

## Legal notice

This project is not affiliated with, endorsed or supported by the TURZX manufacturer. TURZX and related names and logos belong to their owners.

If you hold rights and have concerns about this project, please [open an issue](https://github.com/Horatius80/OPEN-TURZX-OWM/issues). We will gladly resolve them, including changing or removing the project.
