# Third-party packages

Open-TURZX-OWM is GPLv3. `third-party/allowlist.json` is the source of truth; this table mirrors it (checked by the compliance tests). SPDX values come from the package nuspec.

| Id | Version | SPDX | Scope | Purpose |
|----|---------|------|-------|---------|
| System.Formats.Nrbf | 10.0.15 | MIT | shipped | Safe NRBF (.NET binary format) reader for legacy theme data |
| System.IO.Ports | 10.0.15 | MIT | shipped | Serial port access (SerialPortAdapter) |
| Microsoft.Diagnostics.Tracing.TraceEvent | 4.0.0 | MIT | shipped | ETW present-event consumer for FPS; ExcludeAssets build;buildTransitive so native KernelTraceControl.dll/msdia140.dll are not shipped. Part of TraceEvent (inside the TraceEvent package, MIT): Dia2Lib.dll, TraceReloggerLib.dll, Microsoft.Diagnostics.FastSerialization.dll. Transitive via TraceEvent (MIT): Microsoft.Diagnostics.NETCore.Client.dll (0.2.661903), Microsoft.Extensions.DependencyInjection.Abstractions.dll (8.0.2), Microsoft.Extensions.Logging.Abstractions.dll (8.0.3) |
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | shipped | Hardware sensor provider in the out-of-process helper. Unmodified library; source: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| xunit | 2.9.3 | Apache-2.0 | test | Unit test framework |
| xunit.runner.visualstudio | 3.0.2 | Apache-2.0 | test | xunit test adapter |
| Microsoft.NET.Test.Sdk | 17.12.0 | MIT | test | Test host and discovery |
| Microsoft.CodeCoverage | 17.12.0 | MIT | test | Code coverage collector (test-only transitive of Microsoft.NET.Test.Sdk) |
| Microsoft.TestPlatform.ObjectModel | 17.12.0 | MIT | test | Test platform object model (test-only transitive of Microsoft.NET.Test.Sdk) |
| Microsoft.TestPlatform.TestHost | 17.12.0 | MIT | test | Test host (test-only transitive of Microsoft.NET.Test.Sdk) |
| Newtonsoft.Json | 13.0.1 | MIT | test | JSON library used by the test platform (test-only transitive, not shipped) |
| xunit.analyzers | 1.18.0 | Apache-2.0 | test | xunit analyzers (test-only transitive of xunit) |
| xunit.assert | 2.9.3 | Apache-2.0 | test | xunit assertions (test-only transitive of xunit) |
| xunit.core | 2.9.3 | Apache-2.0 | test | xunit core (test-only transitive of xunit) |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 | test | xunit extensibility core (test-only transitive of xunit) |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 | test | xunit extensibility execution (test-only transitive of xunit) |
| xunit.abstractions | 2.0.3 | Apache-2.0 | test | xunit abstractions (test-only transitive of xunit); nuspec has only a licenseUrl (xunit/xunit license.txt), Apache-2.0 per xunit family (maintainer decision 2026-12-02) |
| `runtime.*native.System.IO.Ports` | 10.0.15 | MIT | test | Wildcard: runtime.native.System.IO.Ports and runtime.<rid>.runtime.native.System.IO.Ports (17 rids); restore-only, not shipped |
| Microsoft.Diagnostics.NETCore.Client | 0.2.661903 | MIT | shipped | Transitive of TraceEvent, shipped unmodified (Microsoft.Diagnostics.NETCore.Client.dll) |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.2 | MIT | shipped | Transitive of TraceEvent, shipped unmodified (Microsoft.Extensions.DependencyInjection.Abstractions.dll) |
| Microsoft.Extensions.Logging.Abstractions | 8.0.3 | MIT | shipped | Transitive of TraceEvent, shipped unmodified (Microsoft.Extensions.Logging.Abstractions.dll) |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper; source: https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper; source: https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper; source: https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0 | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper (LICENSE.txt in the package) |
| Mono.Posix.NETStandard | 1.0.0 | MIT | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper (nuspec licenseUrl only: Mono LICENSE, class libraries MIT) |
| System.CodeDom | 10.0.2 | MIT | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper |
| System.IO.FileSystem.AccessControl | 5.0.0 | MIT | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper |
| System.Management | 10.0.2 | MIT | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper |
| System.Reflection.TypeExtensions | 4.7.0 | MIT | shipped | Transitive of LibreHardwareMonitorLib, shipped unmodified in the helper |

## Portable package

`tools/publish.ps1` ships these non-NuGet components and lists them in the package's `THIRD-PARTY-NOTICES.md`. No kernel driver is shipped: the display driver below is a user-mode (UMDF) driver.

Fonts (embedded in OpenTURZX.exe):

- Audiowide, OFL-1.1, `licenses/Audiowide-OFL.txt`
- Oxanium, OFL-1.1, `licenses/Oxanium-OFL.txt`
- Roboto Condensed, OFL-1.1, `licenses/RobotoCondensed-OFL.txt`
- Selawik, OFL-1.1, `licenses/OFL-Selawik-1.1.txt`
- Fluent System Icons, MIT, `licenses/LICENSE-FluentSystemIcons-MIT.txt`
- Noto Sans CJK, OFL-1.1, `licenses/NotoSansCJK-OFL.txt`

FFmpeg (pinned in `third-party/ffmpeg.json`):

- ffmpeg.exe, ffprobe.exe n7.1.3-22-g40b336e650, GPL-3.0-or-later, `licenses/COPYING.GPLv3`
- Source: https://github.com/FFmpeg/FFmpeg/archive/40b336e65043cbde6136ed338a18e3941dd0e6da.tar.gz
- Build recipe: https://github.com/BtbN/FFmpeg-Builds/tree/autobuild-2025-12-31-14-28

## Display driver (Desktop mode)

The package ships the TURZX display driver, `Driver/TURZX_display_driver.inf`, `.dll` and `.cat`, unmodified. It comes from TurzxOpenSource (MIT), https://github.com/xushouzun/TurzxOpenSource @3268dc3b, folder `src/TURZX.WinUsbDisplay.Studio/Driver/`.

It is needed only for the experimental Desktop mode and is installed only after the user confirms. It is a user-mode (UMDF) driver, hosted by Windows' own `WUDFRd.sys`.

## Vendored / referenced source (no package)

- TurzxOpenSource (MIT), https://github.com/xushouzun/TurzxOpenSource @3268dc3b, `src/TURZX.WinUsbDisplay/WinUsbTransport.cs`: endpoint addresses (OUT 0x01 / IN 0x81), CreateFileW access/share/flags constants and the WinUsb_Initialize / SetPipePolicy / WritePipe / ReadPipe call sequence used by `src/OpenTurzx.App/Shell/WinUsbBulkDevice.cs`. Read as reference; adapted, not copied verbatim.

## Inbox (no package)

Some planned dependencies have no NuGet package yet and are not listed in the table.

## LibreHardwareMonitorLib 0.9.6 transitive runtime DLLs

Shipped next to the helper, unmodified. Not separate allowlist rows (not direct PackageVersion entries). MPL-2.0 files stay under MPL-2.0; their source is available at the URLs below.

- DiskInfoToolkit 1.1.2, MPL-2.0, https://github.com/Blacktempel/DiskInfoToolkit
- RAMSPDToolkit-NDD 1.4.2, MPL-2.0, https://github.com/Blacktempel/RAMSPDToolkit
- BlackSharp.Core 1.0.7, MPL-2.0, https://github.com/Blacktempel/BlackSharp
- HidSharp 2.6.4, Apache-2.0 (LICENSE.txt in the package), https://software.seekye.com/hidsharp
- System.Management 10.0.2, System.IO.Ports, System.CodeDom 10.0.2, System.IO.FileSystem.AccessControl 5.0.0, System.Reflection.TypeExtensions 4.7.0, MIT, https://github.com/dotnet/runtime
- Mono.Posix.NETStandard 1.0.0, MIT (nuspec licenseUrl points to the Mono LICENSE: class libraries are MIT), https://github.com/mono/mono
  Shipped natives in the helper and App output: runtimes/win-x64/native/MonoPosixHelper.dll, runtimes/win-x64/native/libMonoPosixHelper.dll, runtimes/win-x86/native/MonoPosixHelper.dll, runtimes/win-x86/native/libMonoPosixHelper.dll (unmodified, MIT, from the Mono.Posix.NETStandard 1.0.0 package).
- Licence texts: `third-party/licenses/<Id>-<Version>.txt`

## Theme Studio port: origin and SPDX policy

- Files copied or adapted from the owner's earlier code are the owner's own work (attested by the project owner) and are under GPL-3.0-or-later and carry `SPDX-License-Identifier: GPL-3.0-or-later` headers.
- Routines that could not be copied were rewritten from specs (clean-room), not copied.
- Decompiled material (vendor model and similar) is excluded from the repo.
- No manufacturer assets are included.
- Coverage: all files under `src/OpenTurzx.App/Editor` and `src/OpenTurzx.App/Themes/Studio*.xaml` have SPDX headers.

- Fluent UI System Icons (commit 41089846), MIT, https://github.com/microsoft/fluentui-system-icons
- Selawik 1.01, OFL-1.1, https://github.com/microsoft/Selawik
- Audiowide Regular (SIL OFL 1.1), OFL-1.1, https://github.com/google/fonts/tree/main/ofl/audiowide (Info bottom strip titles; sha256 c7c0f2b0...ae730, license Audiowide-OFL.txt)
- Oxanium (variable, SIL OFL 1.1), OFL-1.1, https://github.com/google/fonts/tree/main/ofl/oxanium
- Roboto Condensed (static Regular+Bold+Light, v3.016, SIL OFL 1.1), OFL-1.1, https://github.com/googlefonts/roboto-3-classic/releases/tag/v3.016 (Light = `unhinted/static/RobotoCondensed-Light.ttf` from Roboto_v3.016.zip; commit 5166f3d07889bf7d3732fb72e09623d7e52f862b; sha256 85748d16...f99452; Regular sha256 176c5215... matches shipped file; name table: family "Roboto Condensed" (ID 16) / "Light" (ID 17), legacy "Roboto Condensed Light"/"Regular"; usWeightClass 300)
- RobotoCondensed SemiLight and Book (instanced from Roboto v3.016, SIL OFL 1.1), OFL-1.1, created with fontTools instancer 4.69.1 (ital 0, wdth 75, wght 350/450) from `unhinted/Roboto[ital,wdth,wght].ttf` of Roboto_v3.016.zip, renamed and modified version. Files: RobotoCondensedSemiLight-Regular.ttf (sha256 57d231a1b8e5b279a045b8de4fea8b5cc065658be8029eca952b9a9ca1d63ecb), RobotoCondensedSemiLight-Bold.ttf (sha256 578f19491e35f07f3cb5cd82be33490e39b3ae7f1b9877fdfff67ebab3490f9f), RobotoCondensedBook-Regular.ttf (sha256 6bd660326f6f8c80b59bfce27f0b683cd1553ed8a4ffd60ff4207eadcc5f5590), RobotoCondensedBook-Bold.ttf (sha256 3e4813852e81badda66ef642283c1a9f802cbea9748739144fc0db4c312138cc). Bold files repeat the outlines of their Regular files (no simulated bold). Family names: "RobotoCondensed SemiLight"/"RobotoCondensed Book" without space after Roboto on purpose: WPF does not find "Roboto Condensed SemiLight" and silently falls back to Regular.
- RobotoCondensed M500 and SemiBold (instanced from Roboto v3.016, SIL OFL 1.1), OFL-1.1, created with fontTools instancer from `unhinted/Roboto[ital,wdth,wght].ttf` of Roboto_v3.016.zip (ital 0, wdth 75, wght 500/600), renamed and modified version. Files: RobotoCondensedM500-Regular.ttf (sha256 56f1cc100f163e1e6750687deb0712aacf2ee3b49ef866bef3baca7a89812e79), RobotoCondensedM500-Bold.ttf (sha256 74634aca083f4ce02dd56f1afd89953e30ea211419ac1c99714c5bb0fac5fd2b), RobotoCondensedSemiBold-Regular.ttf (sha256 f8695fbb400a0d0ed712f1710eb0032e862e724611b471c4b0100cdd1bb8e33d), RobotoCondensedSemiBold-Bold.ttf (sha256 2957b98e5d8b6f77f18ce5cee550fddf179c12bfbf92f164ab7462fae2b4b66b). Bold files repeat the outlines of their Regular files (no simulated bold). The 500 face is named "M500" because WPF resolves "Medium" in a family name wrongly.
- RobotoCondensed italic and bold italic faces (instanced from Roboto v3.016, SIL OFL 1.1), OFL-1.1, created with fontTools instancer from `unhinted/Roboto[ital,wdth,wght].ttf` of Roboto_v3.016.zip (ital 1, wdth 75, wght 300/350/400/450; bold italics keep the same outlines as their italic), renamed and modified version. Files: RobotoCondensed-LightItalic.ttf (sha256 92036e6f78371bfac3ee6e5f5ddf1005c0581d1d610227928091a68e2f2963cf), RobotoCondensedSemiLight-Italic.ttf (sha256 a6997fee15bd9c422f648679455b80dc8aba904abcd5c2bbb8961c144553ddda), RobotoCondensedSemiLight-BoldItalic.ttf (sha256 778b3aa92aacf09c022063332c851f61110612676720d0832492923681b270db), RobotoCondensed-Italic.ttf (sha256 5d4309237f1bddacc9fa1277b5a1cb5a82273a38232ec0861bf7dc6fe73e3676), RobotoCondensed-BoldItalic.ttf (sha256 6aa8850fcd1830942893731ac6829a1ebb17e612a5fa8788fb5b6ccd3a3eb402), RobotoCondensedBook-Italic.ttf (sha256 6b5c7eb69d2595158833fdd9c45e6ab854fab82c202c2173365f6374d1b9d28b), RobotoCondensedBook-BoldItalic.ttf (sha256 96d0486a41fb5250ae464d257babab9354c5d42cfb663e4854186c7804a3e745)
- History only (removed, not shipped): Michroma-Regular.ttf (OFL-1.1, removed 12612dc5) and RobotoCondensed-VF.ttf (OFL-1.1, replaced by static v3.016 in 4493a70f)

- Segoe Fluent Icons / MDL2 Assets: Windows system font, referenced not shipped (rail device-row icons U+E8AC, U+E932)
