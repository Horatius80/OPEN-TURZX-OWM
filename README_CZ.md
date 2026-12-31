<p align="center"><img src="docs/images/social-preview.png" alt="Open-TURZX-OWM" width="1280"></p>

<p align="center"><a href="README.md">English</a> | <strong>Čeština</strong> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/">Uživatelská příručka (online)</a></p>

# Open-TURZX-OWM

> **OWM = Open Weather Metrics**

Nezávislá clean-room aplikace pod licencí GPL-3.0-or-later pro sekundární USB displeje TURZX ve Windows. Viz `LICENSE` a `docs/THIRDPARTY.md`.

## Jak to celé začalo

Všechno začalo jedním prázdným políčkem. Na displeji TURZX přestalo fungovat počasí, protože server poskytovatele dat přestal odpovídat. Malá závada, ale když si na něco zvyknete každý den, chybí vám to.

Chtěl jsem ji jen opravit. Nejdřív vznikl malý pomocný program, který aplikaci podstrčil data z OpenWeather. Fungoval, a tím to mělo skončit.

Jenže jedna oprava přinesla chuť na další. Počasí se přestěhovalo přímo do aplikace, přibyly jazyky, pak vlastní editor motivů, tmavý režim, formát času AM/PM a jednotný přepínač °C/°F. Z drobné opravy se stal projekt, který mě baví.

Dělám to proto, že mám displeje TURZX rád a myslím, že si zaslouží modernější aplikaci a víc uživatelů. Nejde o konkurenci originálu. Originální aplikaci a oficiální podporu najdete na [turzx.com](https://turzx.com).

## Hlavní funkce

- **13 jazyků** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) s živým přepínáním napříč aplikací, editorem i počasím a podporou světlého, tmavého i systémového režimu.
- **Plynulé vykreslování 4 FPS & atomický start `NAČÍTÁM …`:** živé překreslování 250 ms (4 FPS) s globálním přepínačem **FPS displeje (`1 FPS / 4 FPS`)** (automatické omezení na 1 FPS u pomalejších panelů), dynamicky škálované logo **Open-TURZX-OWM** nad lokalizovaným `NAČÍTÁM …` ve všech 13 jazycích do plného načtení senzorů a počasí a nízká zátěž CPU (~1 %).
- **Předpřihlašovací & lock-screen služba (`OpenTURZX.BootService`):** navázána přímo na **Automatický start** (jednorázové UAC, bezpečný fallback při odmítnutí) — zobrazuje diskrétní **logo + živé hodiny a datum** s pevným 3% jasem už před přihlášením do Windows i po zamknutí `Win+L` a po odhlášení, s plnou podporou více uživatelů, Windows 11 ARSO a samo-úklidem při smazání portable složky.
- **Samostatný Theme Studio editor** (`OpenTURZX.EditorApp`, `asInvoker`) s **analogovými ručičkovými ukazateli** (12 vektorových stylů + vlastní PNG, volitelný ciferník se 4 pozadími a 4 styly stupnic, sdílené prahy, editovatelná `MAX hodnota` s jednotkou v Datové vazbě u všech číselných ukazatelů), **správou vrstev**, **dvoubarevnými přechody**, **dvoukrokovou datovou vazbou**, sjednoceným formátem **`.openturzx`** (zpětně kompatibilní import `.otheme`/`.zip`/`.turtheme`) a exportem `.turtheme` s dialogem ztrát.
- **Rozšířená hardwarová telemetrie a karta Systém:** plná integrace **LibreHardwareMonitor + PawnIO** (`https://pawnio.eu`) odolná vůči 100 % stress-test zátěži (priorita `AboveNormal`, ověřeno v OCCT), volba celkové teploty CPU (**Tctl/Tdie**, **Die average**, **Core/CCD Max**), **CPU po jádrech**, **GPU** (Hot Spot, VRAM, Video Engine), **základní deska** (VRM, PCH, ventilátory), **DDR5/RAM**, **zdraví SSD**, **AIO/PSU/baterie** a **ETW FPS** bezpečné pro anti-cheat.
- **Rozšířené počasí, 3denní předpověď & Fáze měsíce:** integrace **OpenWeatherMap** A1+A2 (teplota, pocitová, min/max, vlhkost, tlak, oblačnost, viditelnost, vítr a nárazy, východ/západ slunce, srážky, demand-driven **3denní předpověď** v řádku/sloupci, **AQI & PM2.5**, vlastní formát `{token}` vč. lokalizovaného `{feelsLabel}`) + **offline astronomická Fáze měsíce** (`ikona` / `text` / `ikona+text` ve všech **6 stylech** včetně 31denní `realistic` sady) a **dynamické barevné prahy** (`warn` / `crit`) pro bary a kroužky.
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

Podklady, inspirace a poděkování:
- **[TurzxOpenSource](https://github.com/xushouzun/TurzxOpenSource)** od **xushouzun** (MIT — reference WinUSB přenosu; viz `docs/THIRDPARTY.md`) a **TURZX** (inspirace a podklad pro volitelný motiv `2Future_HUD` ze samostatného balíčku motivů).
- **[turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python)** od **mathoudebine** — reference modelů a rozlišení displejů.
- **[SilverAzide/Gadgets](https://github.com/SilverAzide/Gadgets)** — vizuální inspirace Rainmeter gadgetů pro volitelný 1920×480 motiv `SilverGadgets` ze samostatného balíčku motivů.
- **Presto-X** — realistická sada ikon fází měsíce (31denní cyklus) použitá pro styl `realistic`.
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** & **[PawnIO](https://pawnio.eu)** — hardwarová telemetrie a senzory.
- **[OpenWeatherMap](https://openweathermap.org/)** — data aktuálního počasí, 3denní předpovědi a kvality vzduchu (AQI/PM2.5).

## Právní upozornění

Projekt není spojen s výrobcem TURZX a není jím schválen ani podporován. TURZX a související názvy a loga patří jejich vlastníkům.

Jste-li držitelem práv a máte k projektu výhrady, [založte prosím issue](https://github.com/Horatius80/OPEN-TURZX-OWM/issues). Rádi je vyřešíme, včetně úprav nebo stažení projektu.
