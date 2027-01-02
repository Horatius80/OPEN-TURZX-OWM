// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T8 RED v5 (S33 "Update 2026-11-20" items 13-15). Runtime lookup by AutomationId / label text on the real SettingsView
// (offscreen, visual tree only), window 1140x800, locale cs.
// Probe (HEAD): gray bottom strip = the ScrollViewer "PageScroll" area below the white 894x745 Canvas
//   (window coords: PageScroll 246;48;894x752 bg F7F7F7 light / 202020 dark; Canvas bottom = 762 -> strip 246;762;894x38).
//   Note now canvas-local 571;682;298x16 (window 817;699), i.e. inside the white canvas, not in the strip.
//   Labels: left "Sitove rozhrani" L=31, its combo L=172 -> offset 141; right labels L=502 -> fields must be L=643 (+-2).
//   Right edges now: CityInput 697+170=867, CityList 695+174=869, CityCurrent 704+170=874. Hledat 693;100;179x35.
[Collection("Views")]
public class S33V4LayoutRedTests
{
    private sealed record Probe(Rect Note, Rect Strip, TextAlignment NoteAlign,
        double LeftLabelL, double LeftComboL, double RightLabelInputL, double RightLabelListL, double RightLabelCurL,
        double InputL, double InputR, double ListL, double ListR, double CurL, double CurR,
        double HlL, double HlT, double HlW, double HlH,
        double LightTop, double DarkTop, double SysTop, double GalTop, double GalH, double UpdTop,
        Rect? Head, Rect Light, Rect Dark, Rect Sys, Rect Gal, Rect Upd, bool HeadSameStyle, string HeadLook, string CityLook, double HeadLeft);

    private sealed class StoredKeySink : IWeatherSettingsSink
    {
        public bool HasKey => true;
        public void SaveKey(string apiKey) => throw new InvalidOperationException("not expected");
        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) => throw new InvalidOperationException("not expected");
    }

    private sealed class UnusedCitySearch : ICitySearch
    {
        public Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct) => throw new InvalidOperationException("not expected");
    }

    private static Probe Run(ThemeMode mode, bool storedKey = false)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        using var ui = new UiSession();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        if (storedKey) vm.AttachCitySearch(new UnusedCitySearch(), new StoredKeySink(), () => "cs");
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs), vm,
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        return ui.Invoke(() =>
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            win.UpdateLayout();
            var all = Walk(win).OfType<FrameworkElement>().ToList();
            FrameworkElement Need(string id)
            {
                var e = all.FirstOrDefault(x => AutomationProperties.GetAutomationId(x) == id);
                Assert.True(e is not null, $"missing AutomationId {id}");
                return e!;
            }
            TextBlock Label(string text)
            {
                var e = all.OfType<TextBlock>().FirstOrDefault(t => t.Text == text && t.Parent is Canvas);
                Assert.True(e is not null, $"missing label '{text}'");
                return e!;
            }
            Rect Win(FrameworkElement e) => e.TransformToAncestor(win).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            var note = all.OfType<TextBlock>().First(t => t.Name == "CityNoKey");
            Assert.DoesNotContain(all, x => AutomationProperties.GetAutomationId(x) == "Set.RestartNote");
            var scroll = all.First(x => x.Name == "PageScroll");
            var canvas = all.OfType<Canvas>().First(c => c.Width == 894 && c.Height == 745);
            var sr = Win(scroll); var cr = Win(canvas);
            var strip = new Rect(sr.Left, cr.Bottom, sr.Width, sr.Bottom - cr.Bottom); // gray area under the white canvas
            var input = Need("Set.Weather.CityInput"); var list = Need("Set.Weather.CityList"); var cur = Need("Set.Weather.CityCurrent");
            var hl = Need("Set.Weather.CitySearch"); var net = Need("Set.Sensors.Netcard");
            var lbNet = Label("Síťové rozhraní");
            var head = all.FirstOrDefault(x => AutomationProperties.GetAutomationId(x) == "Set.Theme.Heading");
            var city = Label("Zadejte město");
            string Look(FrameworkElement? e) => e is TextBlock t ? $"size={t.FontSize} fg={(t.Foreground as SolidColorBrush)?.Color} weight={t.FontWeight}" : "n/a";
            var sameStyle = head is TextBlock ht && ht.Style == city.Style && ht.FontSize == city.FontSize
                && (ht.Foreground as SolidColorBrush)?.Color == (city.Foreground as SolidColorBrush)?.Color;
            var lightEl = Need("Set.General.Theme.Light");
            return new Probe(Win(note), strip, note.TextAlignment,
                Canvas.GetLeft(lbNet), Canvas.GetLeft(net), Canvas.GetLeft(Label("Zadejte město")), Canvas.GetLeft(Label("Vybrat město")), Canvas.GetLeft(Label("Aktuální město")),
                Canvas.GetLeft(input), Canvas.GetLeft(input) + input.Width, Canvas.GetLeft(list), Canvas.GetLeft(list) + list.Width, Canvas.GetLeft(cur), Canvas.GetLeft(cur) + cur.Width,
                Canvas.GetLeft(hl), Canvas.GetTop(hl), hl.Width, hl.Height,
                Canvas.GetTop(Need("Set.General.Theme.Light")), Canvas.GetTop(Need("Set.General.Theme.Dark")), Canvas.GetTop(Need("Set.General.Theme.System")),
                Canvas.GetTop(Need("Set.General.Gallery")), Need("Set.General.Gallery").Height, Canvas.GetTop(Need("Set.Update.Enabled")),
                head is null ? null : Win(head), Win(lightEl), Win(Need("Set.General.Theme.Dark")), Win(Need("Set.General.Theme.System")),
                Win(Need("Set.General.Gallery")), Win(Need("Set.Update.Enabled")), sameStyle, Look(head), Look(city),
                head is null ? double.NaN : Win(head).Left);
        });
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    // Item 13: the notice in the strip (T1615: the key warning, the only one left) is inside it.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void KeyWarning_IsInsideGrayBottomStrip(ThemeMode mode)
    {
        var p = Run(mode);
        Assert.True(p.Strip.Height > 10, $"strip {p.Strip} must exist");
        Assert.True(p.Note.Top >= p.Strip.Top - 1 && p.Note.Bottom <= p.Strip.Bottom + 1, $"note {p.Note} not inside strip {p.Strip} vertically");
        Assert.True(p.Note.Left >= p.Strip.Left - 1 && p.Note.Right <= p.Strip.Right + 1, $"note {p.Note} not inside strip {p.Strip} horizontally");
    }

    // Item 13: centred horizontally and vertically (+-1 px); text itself centred in its box.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void KeyWarning_IsCentredInStrip(ThemeMode mode)
    {
        // user decision 2026-12-25: the notice is centred in the strip; it shows only while the key is missing.
        var p = Run(mode);
        var noteC = new Point(p.Note.Left + p.Note.Width / 2, p.Note.Top + p.Note.Height / 2);
        var stripC = new Point(p.Strip.Left + p.Strip.Width / 2, p.Strip.Top + p.Strip.Height / 2);
        Assert.True(Math.Abs(noteC.X - stripC.X) <= 1, $"note centre X {noteC.X} vs strip centre X {stripC.X} (expected 693)");
        Assert.True(Math.Abs(noteC.Y - stripC.Y) <= 1, $"note centre Y {noteC.Y} vs strip centre Y {stripC.Y} (expected 781)");
        Assert.Equal(TextAlignment.Center, p.NoteAlign);
    }

    // Item 14: field Left = right label Left + (left combo Left - left label Left) = 502 + 141 = 643 (+-2).
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void CityFields_LeftMatchesLeftColumnSpacing(ThemeMode mode)
    {
        var p = Run(mode);
        var off = p.LeftComboL - p.LeftLabelL; // 141
        Assert.InRange(off, 141 - 2, 141 + 2);
        Assert.InRange(p.InputL, p.RightLabelInputL + off - 2, p.RightLabelInputL + off + 2);
        Assert.InRange(p.ListL, p.RightLabelListL + off - 2, p.RightLabelListL + off + 2);
        Assert.InRange(p.CurL, p.RightLabelCurL + off - 2, p.RightLabelCurL + off + 2);
    }

    // Guards (pass now, must stay): right edges, [Hledat], Galerie/Aktualizace place and size.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void RightEdges_Hledat_GalleryUpdate_Unchanged(ThemeMode mode)
    {
        var p = Run(mode);
        Assert.Equal(869, p.InputR); // user 2026-12-03: Enter city right edge = Select city (T083 7dd72b30)
        Assert.Equal(869, p.ListR);
        Assert.Equal(874, p.CurR);
        // T793 351f227d: search button 179 -> 176, right edge 693+176 = 869.
        Assert.Equal((693d, 100d, 176d, 35d), (p.HlL, p.HlT, p.HlW, p.HlH)); // user decision 2026-12-26: K2
        Assert.Equal((630d, 101d, 391d), (p.GalTop, p.GalH, p.UpdTop));
        Assert.Equal(35d, p.Upd.Height);
    }

    // Item 15: heading exists, label style, Left = radios Left.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void ThemeHeading_ExistsInLabelStyle_CentredOnColumn(ThemeMode mode)
    {
        var p = Run(mode);
        Assert.True(p.Head is not null, $"S33 item 15: required AutomationId 'Set.Theme.Heading' (TextBlock 'Vzhled aplikace') is missing; probed radio heights L{p.Light.Height} D{p.Dark.Height} S{p.Sys.Height}, Gal {p.Gal}, Upd {p.Upd}, label height n/a");
        Assert.True(p.HeadSameStyle, $"heading must use same Style/FontSize/Foreground as 'Zadejte město' label: heading [{p.HeadLook}] vs label [{p.CityLook}]");
        var centre = p.Head!.Value.Left + p.Head.Value.Width / 2; // user decision 2026-12-26: centred with lines
        Assert.True(Math.Abs(centre - 929) <= 1, $"heading centre {centre} vs 929");
    }

    // Item 15: top = Galerie top, bottom of Systémový = Aktualizace bottom, 3 equal gaps (+-1).
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void ThemeBlock_BelowHeading_EvenGaps(ThemeMode mode)
    {
        var p = Run(mode);
        Assert.True(p.Head is not null, "S33 item 15: required AutomationId 'Set.Theme.Heading' is missing");
        var h = p.Head!.Value;
        Assert.True(h.Bottom <= p.Light.Top + 4, $"heading {h} above Světlý {p.Light}");
        var g1 = p.Light.Top - h.Bottom; var g2 = p.Dark.Top - p.Light.Bottom; var g3 = p.Sys.Top - p.Dark.Bottom;
        Assert.True(Math.Abs(g2 - g3) <= 1, $"gaps heading/Světlý {g1}, Světlý/Tmavý {g2}, Tmavý/Systémový {g3} must be equal +-1");
    }

    // Item 15: key in every pack.
    [Fact]
    public void ThemeHeadingKey_ExistsInEveryLangPack()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var packs = Directory.GetFiles(Path.Combine(d!.FullName, "lang"), "*.json");
        Assert.Equal(13, packs.Length);
        foreach (var pack in packs)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pack));
            Assert.True(doc.RootElement.TryGetProperty("settings.theme.heading", out var v) && !string.IsNullOrWhiteSpace(v.GetString()),
                $"{Path.GetFileName(pack)} lacks non-empty key 'settings.theme.heading'");
        }
    }
}
