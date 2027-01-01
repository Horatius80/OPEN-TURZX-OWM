<p align="center"><img src="docs/images/social-preview.png" alt="Open-TURZX-OWM" width="1280"></p>

<p align="center"><a href="README.md">English</a> | <strong>Čeština</strong> · <a href="https://horatius80.github.io/OPEN-TURZX-OWM/">Uživatelská příručka (online)</a></p>

# Open-TURZX-OWM

> **OWM = Open Weather Metrics**

Open-TURZX-OWM je nezávislá open-source aplikace pro Windows (GPL-3.0-or-later), která na sekundárních USB displejích TURZX zobrazuje údaje o počítači, počasí a vlastní motivy.

## Ke stažení a instalace

1. Nainstalujte .NET 10 Desktop Runtime (x64).
2. Z [GitHub Releases](https://github.com/Horatius80/OPEN-TURZX-OWM/releases) stáhněte `OpenTURZX-<verze>-win-x64.zip` a rozbalte ho.
3. Pro čtení ventilátorů a teplot nainstalujte ovladač PawnIO z [pawnio.eu](https://pawnio.eu).
4. Spusťte `OpenTURZX.exe` (vyžádá si oprávnění správce).

Windows 10 / 11, 64bitové.

## Hlavní funkce

- **13 jazyků** (`cs`, `de`, `en`, `fr`, `hu`, `it`, `ja`, `ko`, `pl`, `sk`, `ua`, `zh-Hans`, `zh-Hant`) s živým přepínáním napříč aplikací, editorem i počasím a podporou světlého, tmavého i systémového režimu.
- **Plynulý displej:** 4 FPS (po 250 ms) nebo úsporný režim 1 FPS (posuvník **FPS displeje**); malé USB displeje zůstávají vždy na 1 FPS. Dokud se načítají senzory a počasí, displej ukazuje logo Open-TURZX-OWM a text „NAČÍTÁM …“ ve zvoleném jazyce.
- **Pohotovostní obrazovka před přihlášením a při zamknutí:** instaluje se spolu s volbou **Automatický start** (jedno potvrzení správce). Před přihlášením do Windows, na zamykací obrazovce a po odhlášení zobrazuje logo, hodiny a datum s jasem 3 %. Po smazání složky aplikace se sama odstraní.
- **Editor Theme Studio:** analogové ručičkové ukazatele (12 vestavěných stylů nebo vlastní PNG, volitelný ciferník se 4 pozadími a 4 styly stupnic), vrstvy a skupiny, zamykání a skrývání, dvoubarevné přechody, výběr dat ve dvou krocích (zařízení, potom hodnota), vlastní formát .openturzx, import .otheme, .zip a .turtheme a export do .turtheme s upozorněním, co se ztratí.
- **Sledování hardwaru (karta Systém):** LibreHardwareMonitor s ovladačem PawnIO; volba senzoru teploty CPU, jednotlivá jádra CPU, GPU (hot spot, VRAM, video engine), základní deska (VRM, čipset), ventilátory, paměť (počet modulů; liší-li se, jsou vypsány jednotlivě), zdraví SSD, AIO/zdroj/baterie a FPS měřené přes Windows ETW.
- **Počasí, 3denní předpověď a fáze měsíce:** aktuální počasí OpenWeatherMap (teplota, pocitová teplota, minimum a maximum, vlhkost, tlak, oblačnost, viditelnost, vítr a nárazy, východ a západ slunce, srážky), 3denní předpověď v řádku nebo sloupci, kvalita vzduchu (AQI, PM2.5), vlastní formát textu, fáze měsíce počítaná bez internetu v 6 stylech ikon a barevné prahy pro pruhy a kroužky.
- **Experimentální Režim plochy:** u podporovaných USB modelů se displej stane dalším monitorem Windows (potřebuje ovladač přibalený ve složce Driver/); bez potvrzení se sám vrátí zpět.

## Podporované displeje

Program obsahuje definice modelů TURZX těchto velikostí: 2,1", 2,4", 2,8", 3,38", 3,4", 3,5", 4", 4,3", 4,6", 5", 5,2", 6,2", 6,5", 6,8", 8", 8,8", 9,2", 11,3" a 12".

## Uživatelská příručka

[Příručka aplikace](https://horatius80.github.io/OPEN-TURZX-OWM/aplikace.html) a [příručka editoru](https://horatius80.github.io/OPEN-TURZX-OWM/editor.html).

## Aktualizace

Kontrola aktualizací je ve výchozím stavu vypnutá. Po zaškrtnutí **Kontrolovat aktualizace** v Nastavení se aplikace nejvýše jednou denně podívá, zda je na GitHubu nové vydání. Kdykoli ji můžete zkontrolovat i ručně ikonou obnovení vpravo od čísla verze v levém panelu. Existuje-li novější verze, ikonu nahradí podtržený odkaz **Je k dispozici verze X**. Otevře okno se stručným přehledem změn a tlačítky **Přeskočit verzi**, **Později** a **Aktualizovat**. Dokud nekliknete na **Aktualizovat**, nic se nestahuje, a bez zaškrtnuté volby nebo kliknutí na ikonu se aplikace GitHubu na aktualizace neptá.

## Sestavení ze zdrojů

S .NET 10 SDK:

```powershell
dotnet build OpenTurzx.sln -c Release
dotnet test OpenTurzx.sln -c Release --filter "Category!=Release&Category!=Screenshots&Category!=Perf&Category!=Activation"
```

## Původ a poděkování

### Jak to celé začalo

Všechno začalo jedním prázdným políčkem. Na displeji TURZX přestalo fungovat počasí, protože server poskytovatele dat přestal odpovídat. Malá závada, ale když si na něco zvyknete každý den, chybí vám to.

Chtěl jsem ji jen opravit. Nejdřív vznikl malý pomocný program, který aplikaci podstrčil data z OpenWeather. Fungoval, a tím to mělo skončit.

Jenže jedna oprava přinesla chuť na další. Počasí se přestěhovalo přímo do aplikace, přibyly jazyky, pak vlastní editor motivů, tmavý režim, formát času AM/PM a jednotný přepínač °C/°F. Z drobné opravy se stal projekt, který mě baví.

Dělám to proto, že mám displeje TURZX rád a myslím, že si zaslouží modernější aplikaci a víc uživatelů. Nejde o konkurenci originálu. Originální aplikaci a oficiální podporu najdete na [turzx.com](https://turzx.com).

### Původ a licence

Nezávislá clean-room aplikace pod licencí GPL-3.0-or-later pro sekundární USB displeje TURZX ve Windows. Viz `LICENSE` a `docs/THIRDPARTY.md`.

- Část kódu Theme Studia je vlastní práce autora (autor to potvrzuje), upravená pod GPL-3.0-or-later s hlavičkami SPDX-License-Identifier: GPL-3.0-or-later.
- Ostatní rutiny byly přepsány čistě podle specifikací (clean-room), nikoli zkopírovány. Dekompilovaný kód výrobce je z repozitáře vyloučen.
- Kód aplikace ani UI neobsahují dekompilovaný kód výrobce; složka `Driver/` obsahuje podepsaný balíček ovladače potřebný pro experimentální Režim plochy ve Windows.

### Poděkování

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
