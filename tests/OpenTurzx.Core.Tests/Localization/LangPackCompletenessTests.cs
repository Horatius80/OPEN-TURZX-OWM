// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// T307: every en.json key must exist with a non-empty value and identical placeholders in each shipped non-en pack.
// Headless: reads repo-root lang/*.json only, no UI, no input.
public sealed class LangPackCompletenessTests
{
    private static readonly string[] NonEnTags = { "cs", "de", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant" };
    private static readonly Regex PlaceholderRegex = new(@"\{[A-Za-z0-9_]+\}", RegexOptions.Compiled);

    [Fact]
    public void AllShippedPacks_HaveEveryEnKeyNonEmptyWithMatchingPlaceholders()
    {
        var langDir = Path.Combine(RepoRoot(), "lang");
        var en = LoadPack(Path.Combine(langDir, "en.json"));
        Assert.True(en.Count > 0, "en.json has no translatable keys; the completeness check would be vacuous.");

        var report = new StringBuilder();
        foreach (var tag in NonEnTags)
        {
            var path = Path.Combine(langDir, tag + ".json");
            if (!File.Exists(path))
            {
                report.AppendLine($"[{tag}] pack file missing: {path}");
                continue;
            }

            var problems = FindProblems(en, LoadPack(path));
            foreach (var problem in problems) report.AppendLine($"[{tag}] {problem}");
        }

        Assert.True(report.Length == 0,
            "Language pack completeness failed (en keys: " + en.Count + "):\n" + report);
    }

    // T933: since T931 the theme runs while settings change; no pack may still say a stop is needed first.
    // The new text does mention stopping (memory clear, file changes, restart), so match only the old sentences.
    private const string OldStopFirstPhrases =
        "stop it before changing|jej zastavte|stoppen sie es, bevor|arrêtez-le avant|módosítása előtt állítsa le|"
        + "変更する前に停止|ho zastavte|변경하기 전에 중지|更改设备设置前请先停止|變更裝置設定前請先停止";

    [Fact]
    public void RunTipMsg_NoPackSaysSettingsNeedAStop()
    {
        var langDir = Path.Combine(RepoRoot(), "lang");
        var problems = new List<string>();
        foreach (var tag in new[] { "en" }.Concat(NonEnTags))
        {
            var pack = LoadPack(Path.Combine(langDir, tag + ".json"));
            if (pack.ContainsKey("dev.theme.stopFirst.title") || pack.ContainsKey("dev.theme.stopFirst.msg"))
                problems.Add($"[{tag}] obsolete dev.theme.stopFirst.* keys still present");
            var tip = pack.TryGetValue("dev.run.tip.msg", out var value) ? value : string.Empty;
            if (tip.Length == 0) problems.Add($"[{tag}] dev.run.tip.msg missing");
            else if (Regex.IsMatch(tip, OldStopFirstPhrases, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                problems.Add($"[{tag}] dev.run.tip.msg still tells the user to stop: {tip}");
        }
        Assert.True(problems.Count == 0, "T933 run-tip checks failed:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void ProductName_IsNeverTranslated()
    {
        const string product = "Open TURZX";
        var langDir = Path.Combine(RepoRoot(), "lang");
        var en = LoadPack(Path.Combine(langDir, "en.json"));
        var keys = en.Where(kv => kv.Value.Contains(product, StringComparison.Ordinal)).Select(kv => kv.Key).ToList();
        Assert.Contains("ui.rail.build", keys);

        var problems = new List<string>();
        foreach (var tag in NonEnTags)
        {
            var pack = LoadPack(Path.Combine(langDir, tag + ".json"));
            foreach (var key in keys)
                if (!pack.TryGetValue(key, out var value) || !value.Contains(product, StringComparison.Ordinal))
                    problems.Add($"[{tag}] {key}: {value}");
        }
        Assert.True(problems.Count == 0, "product name translated:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void CzechValueRangeText_IsCorrect()
    {
        var langDir = Path.Combine(RepoRoot(), "lang");
        var cs = LoadPack(Path.Combine(langDir, "cs.json"));
        var actual = cs["edt.msg.value.range"];
        Assert.Equal("Hodnota je mimo rozsah. Povoleno: {min} až {max}.", actual);
    }

    [Theory]
    [InlineData("cs", "Prvek {index}: chybí datová vazba, prvek se přeskočí")]
    [InlineData("ja", "要素 {index}: データバインディングがないため、要素をスキップします")]
    public void MissingBindingText_UsesTheEditorBindingTerm(string tag, string expected)
    {
        var pack = LoadPack(Path.Combine(RepoRoot(), "lang", tag + ".json"));
        Assert.Equal(expected, pack["edt.vmsg.element.nobinding"]);
    }

    [Fact]
    public void FindProblems_ReportsMissingEmptyAndPlaceholderMismatchByName()
    {
        var en = new Dictionary<string, string>
        {
            ["ui.missing.lbl"] = "Missing key",
            ["ui.empty.lbl"] = "Empty value",
            ["ui.count.lbl"] = "Items: {count}",
            ["ui.ok.btn"] = "OK",
        };
        var pack = new Dictionary<string, string>
        {
            ["ui.empty.lbl"] = "   ",
            ["ui.count.lbl"] = "Položky: {total}",
            ["ui.ok.btn"] = "OK",
        };

        var problems = FindProblems(en, pack);
        var joined = string.Join("\n", problems);

        Assert.Equal(3, problems.Count);
        Assert.Contains("ui.missing.lbl", joined);
        Assert.Contains("ui.empty.lbl", joined);
        Assert.Contains("ui.count.lbl", joined);
    }

    // Returns one line per missing key, empty value, or placeholder-set mismatch against en.
    private static List<string> FindProblems(IReadOnlyDictionary<string, string> en, IReadOnlyDictionary<string, string> pack)
    {
        var problems = new List<string>();
        foreach (var (key, enValue) in en)
        {
            if (!pack.TryGetValue(key, out var value))
            {
                problems.Add($"missing: {key}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                problems.Add($"empty: {key}");
                continue;
            }

            var enPlaceholders = Placeholders(enValue);
            var packPlaceholders = Placeholders(value);
            if (!enPlaceholders.SetEquals(packPlaceholders))
            {
                problems.Add($"placeholder mismatch: {key} (en {{{string.Join(",", enPlaceholders.OrderBy(p => p, StringComparer.Ordinal))}}} vs pack {{{string.Join(",", packPlaceholders.OrderBy(p => p, StringComparer.Ordinal))}}})");
            }
        }

        return problems;
    }

    // T1019: the number follows a colon, so no word depends on it.
    [Theory]
    [InlineData("cs", "Písma motivu \"{theme}\", která nejsou nainstalovaná: {n}. Stáhněte volné (OFL) náhrady podobného vzhledu.", "Otevřeno {file} (počet prvků: {count})", "Skryto: {count}", "Vybráno: {count}")]
    [InlineData("sk", "Písma motívu \"{theme}\", ktoré nie sú nainštalované: {n}. Stiahnite voľné (OFL) náhrady podobného vzhľadu.", "Otvorené {file} (počet prvkov: {count})", "Skryté: {count}", "Vybrané: {count}")]
    [InlineData("en", "Fonts of theme \"{theme}\" that are not installed: {n}. Download free (OFL) look-alikes.", "Opened {file} (items: {count})", "Hidden: {count}", "Selected: {count}")]
    [InlineData("de", "Nicht installierte Schriften des Designs \"{theme}\": {n}. Laden Sie ähnlich aussehende freie (OFL) Ersatzschriften herunter.", "{file} geöffnet (Elemente: {count})", "Ausgeblendet: {count}", "Ausgewählt: {count}")]
    [InlineData("fr", "Polices du thème \"{theme}\" qui ne sont pas installées : {n}. Téléchargez des substituts libres (OFL) d'aspect similaire.", "{file} ouvert (éléments : {count})", "Masqués : {count}", "Sélectionnés : {count}")]
    [InlineData("hu", "A(z) \"{theme}\" téma nem telepített betűtípusai: {n}. Töltsön le hasonló megjelenésű, szabad (OFL) helyettesítőket.", "Megnyitva: {file} (elemek: {count})", "Rejtve: {count}", "Kijelölve: {count}")]
    public void CountedTexts_PutTheNumberAfterAColon(string tag, string intro, string opened, string hidden, string multisel)
    {
        var pack = LoadPack(Path.Combine(RepoRoot(), "lang", tag + ".json"));
        Assert.Equal(intro, pack["fonts.intro"]);
        Assert.Equal(opened, pack["edt.msg.opened"]);
        Assert.Equal(hidden, pack["sysinfo.filter.hiddenCount"]);
        Assert.Equal(multisel, pack["edt.status.multisel"]);
    }

    // T1126: values that stay the same as English on purpose (brand, technical, loanword), per language.
    private static readonly Dictionary<string, string[]> AllowedSameAsEnglish = new(StringComparer.Ordinal)
    {
        ["common.ok.btn"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["abt.license.id"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["tray.tooltip.label"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["wx.state.offline"] = new[] { "cs", "de", "hu", "sk" },
        ["imp.title"] = new[] { "cs", "sk" },
        ["app.title"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["dlg.btn.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["wx.section.openweather"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.en"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" },
        ["set.general.language.cs"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.sk"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.de"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.fr"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.hu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.ja"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.ko"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.zh-Hans"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.general.language.zh-Hant"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.add.video.btn"] = new[] { "cs", "de", "sk" , "it" },
        ["edt.prop.id"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.prop.x"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.prop.y"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.prop.binding.max"] = new[] { "cs", "de", "fr", "hu", "sk" },
        ["edt.prop.text"] = new[] { "cs", "de", "sk" },
        ["edt.prop.fahrenheit"] = new[] { "cs", "de", "fr", "hu", "sk" , "it", "pl" },
        ["edt.kind.video"] = new[] { "cs", "de", "sk" , "it" },
        ["edt.dlg.newtheme.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["edt.dlg.textprompt.text.label"] = new[] { "cs", "de", "sk" },
        ["edt.dlg.textprompt.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["edt.dlg.bgcolor.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["edt.pick.color.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["edt.pick.font.ok"] = new[] { "cs", "de", "fr", "hu", "ja", "sk" , "it", "pl", "ua" },
        ["edt.pick.font.boldglyph"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["ui.rail.build"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant", "it", "pl", "ua" },
        ["ui.info.cpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["ui.info.gpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["ui.info.ram"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["ui.info.data"] = new[] { "cs" },
        ["ui.info.disk"] = new[] { "cs", "sk" },
        ["sysinfo.group.cpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["sysinfo.group.gpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["sysinfo.group.ram"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["sysinfo.fan.cpuopt"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.tb.add.data"] = new[] { "cs" },
        ["edt.tb.add.text"] = new[] { "cs", "de", "sk" },
        ["edt.tb.add.video"] = new[] { "cs", "de", "sk" , "it" },
        ["edt.tb.background.video"] = new[] { "cs", "de", "sk" , "it" },
        ["edt.tb.file.new.shortcut"] = new[] { "cs", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.tb.file.open.shortcut"] = new[] { "cs", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.tb.file.save.shortcut"] = new[] { "cs", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["edt.tb.view.actual100.shortcut"] = new[] { "cs", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fps.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.cpuopt.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case3.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case4.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case5.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case6.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case7.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.fan.case8.name"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["data.group.cpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans" , "it", "pl", "ua" },
        ["data.group.gpu"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans" , "it", "pl", "ua" },
        ["data.group.ram"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk" , "it", "pl", "ua" },
        ["data.group.disk"] = new[] { "cs", "sk" },
        ["data.group.fps"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hant" , "it", "pl", "ua" },
        ["set.model.cpu.label"] = new[] { "cs" },
        ["set.model.gpu.label"] = new[] { "cs" },
        ["set.model.auto.label"] = new[] { "cs" },
        ["set.sensors.gpu.label"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["set.display.fahrenheit.label"] = new[] { "cs", "de", "fr", "hu", "sk" , "it" },
        ["edt.video.progress.text"] = new[] { "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" , "it", "pl", "ua" },
        ["common.time.am"] = new[] { "de", "fr" , "it", "pl", "ua" },
        ["common.time.pm"] = new[] { "de", "fr" , "it", "pl", "ua" },
        ["common.wind.n"] = new[] { "de", "fr" , "it", "pl" },
        ["common.wind.s"] = new[] { "de", "fr" , "it", "pl" },
        ["common.wind.sw"] = new[] { "de" , "pl" },
        ["common.wind.w"] = new[] { "de" , "pl" },
        ["common.wind.nw"] = new[] { "de" , "pl" },
        ["sysinfo.nav"] = new[] { "de" , "pl" },
        ["set.general.fontweight.2"] = new[] { "de", "fr" },
        ["thm.preview.state.live"] = new[] { "de" },
        ["set.display.units.imperial"] = new[] { "de" },
        ["dev.detail.flip.horizontal"] = new[] { "de", "fr" },
        ["dev.detail.offlinemode.standard"] = new[] { "de", "fr" , "it" },
        ["edt.add.ring.btn"] = new[] { "de" },
        ["edt.prop.title"] = new[] { "de" },
        ["edt.prop.pattern"] = new[] { "de", "fr" , "pl" },
        ["edt.kind.ring"] = new[] { "de" },
        ["edt.val.part.minute"] = new[] { "de" },
        ["edt.binding.sub.partition"] = new[] { "de", "fr" },
        ["edt.dlg.newtheme.orienth"] = new[] { "de", "fr" },
        ["edt.dlg.bgcolor.transparent"] = new[] { "de", "fr" },
        ["edt.dlg.imgadjust.zoom"] = new[] { "de", "fr" , "it" },
        ["ui.nav.info"] = new[] { "de" , "it" },
        ["ui.rail.version"] = new[] { "de", "fr" },
        ["ui.info.system"] = new[] { "de" , "pl" },
        ["ui.info.page"] = new[] { "de" },
        ["sysinfo.net.down"] = new[] { "de" , "it" },
        ["sysinfo.net.up"] = new[] { "de" , "it" },
        ["edt.tb.add.animation"] = new[] { "de", "fr" },
        ["edt.tb.add.ring"] = new[] { "de" },
        ["edt.tb.background.transparent"] = new[] { "de", "fr" },
        ["edt.tb.orientation.horizontal"] = new[] { "de" },
        ["data.clock.ampm.name"] = new[] { "de", "fr" , "it", "pl", "ua" },
        ["data.group.audio"] = new[] { "de", "fr" , "it" },
        ["common.wind.ne"] = new[] { "fr" , "it", "pl" },
        ["common.wind.e"] = new[] { "fr" , "it", "pl" },
        ["common.wind.se"] = new[] { "fr" , "it", "pl" },
        ["settings.netUnit.bits"] = new[] { "fr" },
        ["settings.netUnit.bits1024"] = new[] { "fr" },
        ["dev.detail.flip.vertical"] = new[] { "fr" },
        ["dev.s18.rotation.label"] = new[] { "fr" },
        ["edt.add.image.btn"] = new[] { "fr" },
        ["edt.prop.visible"] = new[] { "fr" },
        ["edt.prop.rotation"] = new[] { "fr" },
        ["edt.prop.segments"] = new[] { "fr" },
        ["edt.prop.direction"] = new[] { "fr" },
        ["edt.prop.portraitMode"] = new[] { "fr" },
        ["edt.prop.pivotX"] = new[] { "fr" },
        ["edt.prop.pivotY"] = new[] { "fr" },
        ["edt.kind.image"] = new[] { "fr" },
        ["edt.val.field.text"] = new[] { "fr" },
        ["edt.validation.label"] = new[] { "fr" },
        ["edt.dlg.newtheme.orient.label"] = new[] { "fr" },
        ["edt.dlg.newtheme.orientv"] = new[] { "fr" },
        ["info.ram.total"] = new[] { "fr" },
        ["ui.info.total"] = new[] { "fr" },
        ["sysinfo.ram.total"] = new[] { "fr" },
        ["edt.tb.add.image"] = new[] { "fr" },
        ["edt.tb.background.image"] = new[] { "fr" },
        ["edt.tb.orientation"] = new[] { "fr" },
        ["data.audio.volume.name"] = new[] { "fr" , "it" },
        ["data.clock.date.name"] = new[] { "fr" },
        ["set.fans.open"] = new[] { "fr" },
        ["dev.desktopMode.confirmOk"] = new[] { "cs", "de", "fr", "hu", "it", "ja", "pl", "sk", "ua" },
        ["edt.prop.font"] = new[] { "cs", "sk" },
        ["common.no.btn"] = new[] { "it" },
        ["dev.s18.start.btn"] = new[] { "pl" },
        ["dlg.btn.no"] = new[] { "it" },
        ["edt.prop.gradient"] = new[] { "pl" },
        ["set.general.compat.tooltip"] = new[] { "pl" },
        ["set.general.gallery.tooltip"] = new[] { "cs", "pl", "sk" },
        ["edt.val.displaymode.text"] = new[] { "cs", "de", "sk" },
        ["edt.val.iconset.modern"] = new[] { "de", "hu" },
        ["data.group.extra.ram"] = NonEnTags,
        ["sysinfo.label.ccd"] = NonEnTags,
        ["sysinfo.label.video"] = NonEnTags,
        ["sysinfo.label.hotspot"] = NonEnTags,
        ["sysinfo.label.pch"] = new[] { "fr", "hu", "it", "pl" },
        ["sysinfo.fan.case3"] = new[] { "it" },
        ["sysinfo.fan.case4"] = new[] { "it" },
        ["sysinfo.fan.case5"] = new[] { "it" },
        ["sysinfo.fan.case6"] = new[] { "it" },
        ["sysinfo.fan.case7"] = new[] { "it" },
        ["sysinfo.fan.case8"] = new[] { "it" },
        ["edt.val.field.pm25"] = NonEnTags,
        ["data.weather.pm25.name"] = NonEnTags,
        ["edt.prop.format.tip"] = NonEnTags,
        ["data.fps.frametime.name"] = NonEnTags,
        ["data.fps.low1.name"] = NonEnTags,
        ["data.fps.mode.name"] = NonEnTags,
    };

    [Fact]
    public void AllShippedPacks_HaveNoUntranslatedEnglishText()
    {
        var langDir = Path.Combine(RepoRoot(), "lang");
        var en = LoadPack(Path.Combine(langDir, "en.json"));
        var problems = new List<string>();
        foreach (var tag in NonEnTags)
        {
            var pack = LoadPack(Path.Combine(langDir, tag + ".json"));
            foreach (var (key, enValue) in en)
            {
                if (!pack.TryGetValue(key, out var value) || value != enValue) continue;
                if (!value.Any(char.IsLetter)) continue;
                if (AllowedSameAsEnglish.TryGetValue(key, out var langs) && langs.Contains(tag)) continue;
                problems.Add($"[{tag}] untranslated English text: {key}");
            }
        }
        Assert.True(problems.Count == 0, "Untranslated English text in shipped packs:\n" + string.Join("\n", problems));
    }

    private static HashSet<string> Placeholders(string text)
    {
        var unescaped = text.Replace("{{", string.Empty).Replace("}}", string.Empty);
        return PlaceholderRegex.Matches(unescaped).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
    }

    // Flat dotted-key JSON pack; "_meta.*" keys are metadata and skipped.
    private static Dictionary<string, string> LoadPack(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?.AsObject()
            ?? throw new InvalidDataException($"Not a JSON object: {path}");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, node) in root)
        {
            if (key.StartsWith("_meta.", StringComparison.Ordinal)) continue;
            result[key] = node?.GetValue<string>() ?? string.Empty;
        }

        return result;
    }

    // T1084: editor property texts exist in every pack; kind names match the default layer names.
    [Fact]
    public void EditorPropertyTexts_AreInEveryPackAndKindNamesMatchLayerNames()
    {
        var props = ("id title x y visible rotation alpha width height diameter thickness length startAngle sweep segments "
            + "segments.arc segments.length segments.gap roundCaps reverse trackVisible trackFilled border borderWidth "
            + "borderColor fillColor trackColor fillAlpha trackAlpha direction cornerRadius knobSize gradient columnWidth "
            + "scale newestSide lineColor lineWidth binding.max binding.showUnit source still externalPath fit cropX cropY "
            + "cropW cropH turn portraitMode text font font.fallback font.fontAsset font.bold font.letterSpacing font.align "
            + "font.color font.gradient.to part pivotX pivotY anchorX anchorY smooth pattern field unit fahrenheit name "
            + "author background refreshMs videoFrameRate canvas.width canvas.height").Split(' ');
        var values = ("direction.ltr direction.rtl direction.ttb direction.btt newestside.left newestside.right "
            + "font.align.left font.align.center font.align.right part.hour part.minute part.second fit.fill fit.contain "
            + "fit.cover fit.stretch field.text field.temperature field.humidity field.windspeed field.city").Split(' ');
        var kinds = "image video label ring bar chart hand datetime weather".Split(' ');
        var keys = props.Select(k => "edt.prop." + k)
            .Concat(values.Select(k => "edt.val." + k))
            .Concat(kinds.Select(k => "edt.kind." + k))
            .ToArray();
        var problems = new List<string>();
        foreach (var tag in new[] { "en" }.Concat(NonEnTags))
        {
            var pack = LoadPack(Path.Combine(RepoRoot(), "lang", tag + ".json"));
            var missing = keys.Where(k => !pack.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v)).ToList();
            if (missing.Count > 0) problems.Add($"[{tag}] missing {missing.Count}: {string.Join(", ", missing.Take(3))}");
            foreach (var kind in kinds)
                if (pack.TryGetValue("edt.kind." + kind, out var name) && name != pack["edt.tb.add." + kind])
                    problems.Add($"[{tag}] edt.kind.{kind} '{name}' differs from the layer name");
            if (pack["edt.add.hand.btn"] == "Ruka") problems.Add($"[{tag}] edt.add.hand.btn is a body hand, not a clock hand");
        }
        Assert.True(problems.Count == 0, "T1084 editor texts:\n" + string.Join("\n", problems));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
