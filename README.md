<p align="center"><img src="docs/images/social-preview.png" alt="Open-TURZX-OWM" width="1280"></p>

<p align="center"><strong>English</strong> | <a href="README_CZ.md">Čeština</a> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/en/">User Guide</a></p>

# Open-TURZX-OWM

> **OWM = Open Weather Metrics**

Open-TURZX-OWM is an independent, open-source Windows app (GPL-3.0-or-later) that shows PC sensors, weather and your own themes on TURZX USB secondary displays.

## Download and installation

1. Install the .NET 10 Desktop Runtime (x64).
2. Download `OpenTURZX-<version>-win-x64.zip` from [GitHub Releases](https://github.com/Horatius80/OPEN-TURZX-OWM/releases) and extract it.
3. Install the PawnIO driver from [pawnio.eu](https://pawnio.eu) for fan and temperature readings.
4. Run `OpenTURZX.exe` (it asks for administrator rights).

Windows 10 / 11, 64-bit.

## Main features

- **13 languages** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) with live switching across the app, editor, and weather, plus Light / Dark / System UI themes.
- **Smooth display:** 4 FPS (every 250 ms) or 1 FPS power-saving mode (slider **Display FPS**); small USB displays always stay at 1 FPS. While sensors and weather are loading, the display shows the Open-TURZX-OWM logo and "LOADING …" in your language.
- **Standby screen before logon and on the lock screen:** installed together with **Auto Start** (one administrator confirmation). Shows the logo, clock and date at 3 % brightness before Windows logon, on the lock screen and after sign-out. It is removed automatically if you delete the app folder.
- **Theme Studio editor:** analog needle gauges (12 built-in styles or your own PNG, optional dial with 4 backgrounds and 4 tick styles), layers and groups, locking and visibility, two-color gradients, data binding in two steps (device, then value), its own .openturzx format, import of .otheme, .zip and .turtheme, and .turtheme export with a warning about what gets lost.
- **Hardware monitoring (System page):** LibreHardwareMonitor with the PawnIO driver; choice of CPU temperature sensor, CPU per core, GPU (hot spot, VRAM, video engine), motherboard (VRM, chipset), fans, memory (number of modules; modules are listed one by one when they differ), SSD health, AIO/PSU/battery and FPS measured through Windows ETW.
- **Weather, 3-day forecast and Moon phase:** OpenWeatherMap current weather (temperature, feels like, min/max, humidity, pressure, cloudiness, visibility, wind and gusts, sunrise/sunset, rain), 3-day forecast in row or column layout, air quality (AQI, PM2.5), your own text format, Moon phase calculated offline in 6 icon styles, and color thresholds for bars and rings.
- **Experimental Desktop mode:** on supported USB models the display becomes an additional Windows monitor (needs the driver included in Driver/); it returns automatically unless you confirm.

## Supported displays

The program has definitions for TURZX models of these sizes: 2.1", 2.4", 2.8", 3.38", 3.4", 3.5", 4", 4.3", 4.6", 5", 5.2", 6.2", 6.5", 6.8", 8", 8.8", 9.2", 11.3" and 12".

## User guide

[App guide](https://horatius80.github.io/OPEN-TURZX-OWM/en/app.html) and [editor guide](https://horatius80.github.io/OPEN-TURZX-OWM/en/editor.html).

## Updates

The update check is off by default. Tick **Check for updates** in Settings to let the app look for a new release on GitHub, at most once a day. You can also check at any time with the refresh icon right of the version number in the side bar. When a newer version exists, the icon is replaced by the underlined link **Version X is available**. It opens a window with a short list of changes and the buttons **Skip version**, **Later** and **Update**. Nothing is downloaded until you click **Update**, and the app does not ask GitHub about updates unless the box is ticked or you click the icon.

## Build from source

With the .NET 10 SDK:

```powershell
dotnet build OpenTurzx.sln -c Release
dotnet test OpenTurzx.sln -c Release --filter "Category!=Release&Category!=Screenshots&Category!=Perf&Category!=Activation"
```

## Origin and credits

### How it all started

It all started with one empty field. Weather stopped working on the TURZX display because the data provider's server stopped responding. A small glitch, but when you get used to something every day, you miss it.

I only wanted to fix it. First came a small helper program that fed the app data from OpenWeather. It worked, and that should have been the end of it.

But one fix made me want the next. Weather moved straight into the app, then came languages, a custom theme editor, dark mode, AM/PM time and a single °C/°F switch. A small fix turned into a project I enjoy.

I do this because I like TURZX displays and I think they deserve a more modern app and more users. It is not meant to compete with the original. The original app and official support are at [turzx.com](https://turzx.com).

### Origin and license

Independent GPL-3.0-or-later clean-room application for TURZX USB secondary displays on Windows. See `LICENSE` and `docs/THIRDPARTY.md`.

- Part of the Theme Studio code is the author's own work (attested by the author), adapted under GPL-3.0-or-later with SPDX-License-Identifier: GPL-3.0-or-later headers.
- Other routines were rewritten from specifications (clean-room), not copied. Decompiled vendor code is excluded from the repository.
- Application code and UI contain no decompiled manufacturer code; `Driver/` holds the signed display driver package required by Windows for experimental Desktop mode.

### Credits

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
