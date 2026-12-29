<p align="center"><img src="docs/images/logo.png" alt="Open-TURZX-OWM" width="400"></p>

<p align="center"><a href="README.md">English</a> | <strong>Čeština</strong> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/">Uživatelská příručka (online)</a></p>

# Open-TURZX-OWM

Nezávislá clean-room aplikace pod licencí GPL-3.0-or-later pro sekundární USB displeje TURZX ve Windows. Viz `LICENSE` a `docs/THIRDPARTY.md`.

## Jak to celé začalo

Všechno začalo jedním prázdným políčkem. Na displeji TURZX přestalo fungovat počasí, protože server poskytovatele dat přestal odpovídat. Malá závada, ale když si na něco zvyknete každý den, chybí vám to.

Chtěl jsem ji jen opravit. Nejdřív vznikl malý pomocný program, který aplikaci podstrčil data z OpenWeather. Fungoval, a tím to mělo skončit.

Jenže jedna oprava přinesla chuť na další. Počasí se přestěhovalo přímo do aplikace, přibyly jazyky, pak vlastní editor motivů, tmavý režim, formát času AM/PM a jednotný přepínač °C/°F. Z drobné opravy se stal projekt, který mě baví.

Dělám to proto, že mám displeje TURZX rád a myslím, že si zaslouží modernější aplikaci a víc uživatelů. Nejde o konkurenci originálu. Originální aplikaci a oficiální podporu najdete na [turzx.com](https://turzx.com).

## Hlavní funkce

- **13 jazyků** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) s živým přepínáním napříč aplikací, editorem i počasím a podporou světlého, tmavého i systémového režimu.
- **Samostatný Theme Studio editor** (`OpenTURZX.EditorApp`, `asInvoker`) se **správou vrstev** (pevné Pozadí + až 3 uživatelské vrstvy), **zamykáním a skrýváním objektů i celých vrstev**, **dvoubarevnými přechody** pro pruhy/kroužky/text, **dvoukrokovou datovou vazbou** (jen senzory dostupné na daném HW s živými hodnotami), kategorizovanými ukázkovými daty, podporou subtypů písem, stažením náhradních fontů, historií kroků a video/obrázkovým pozadím (landscape i portrait).
- **Rozšířená hardwarová telemetrie a karta Systém:** plná integrace **LibreHardwareMonitor + PawnIO** (`https://pawnio.eu`) s rychlým přednačtením senzorů už během Splash screenu — **monitoring CPU po jednotlivých jádrech** (vytížení, takty, příkon, VID, CCD1/CCD2), **GPU** (Hot Spot, teplota a takt VRAM, otáčky/% ventilátoru, Video Engine), **základní deska** (VRM, PCH, všechny ventilátory a pumpa), **DDR5/RAM**, **zdraví SSD**, **AIO chlazení**, **PSU**, **baterie** a **ETW FPS** (DXGI MPO / DxgKrnl) bezpečné pro anti-cheat.
- **Bohaté zobrazení počasí:** integrace **OpenWeatherMap** se **6 styly ikon** (`monoOutline`, `monoFilled`, `colorOutline`, `colorFilled`, `classicColor` a `realistic` včetně nočních variant), flexibilním zarovnáním ikony vůči textu, globálním `°C`/`°F` a 12h/24h formátem.
- **Experimentální Režim plochy:** přepnutí podporovaných `0x1CBE` displejů do režimu dalšího monitoru Windows (`Driver/TURZX_display_driver.*` + 20s bezpečnostní návrat).

## Sestavení a testy (Windows, .NET 10)

```powershell
dotnet build OpenTurzx.sln -c Release
pwsh -NoProfile -File tools/test.ps1
```

## Theme Studio port: původ a zásady SPDX

- Soubory skupin A a B1 jsou vlastní práce autora (potvrzeno v `docs/audits/themestudio-attestation.md`, `docs/audits/themestudio-provenance.md`), upravené pod `GPL-3.0-or-later` s hlavičkami `SPDX-License-Identifier: GPL-3.0-or-later`.
- Rutiny skupiny B2 byly přepsány čistě podle specifikací; skupina C (dekompilovaný kód výrobce) je z repozitáře vyloučena.
- Kód aplikace ani UI neobsahují dekompilovaný kód výrobce; složka `Driver/` obsahuje podepsaný balíček ovladače potřebný pro experimentální Režim plochy ve Windows.

## Poděkování

Hlavní architekt projektu: **Rikhaartti**. Kód byl napsán s pomocí **Claude Code** a **Antigravity**.

Technické a protokolové podklady: **[TurzxOpenSource](https://github.com/xushouzun/TurzxOpenSource)** od **xushouzun** (MIT — reference WinUSB přenosu; viz docs/THIRDPARTY.md) a **[turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python)** (reference modelů a rozlišení displejů).

## Právní upozornění

Projekt není spojen s výrobcem TURZX a není jím schválen ani podporován. TURZX a související názvy a loga patří jejich vlastníkům.

Jste-li držitelem práv a máte k projektu výhrady, [založte prosím issue](https://github.com/Horatius80/OPEN-TURZX-OWM/issues). Rádi je vyřešíme, včetně úprav nebo stažení projektu.
