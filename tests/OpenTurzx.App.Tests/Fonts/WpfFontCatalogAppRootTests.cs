// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// T892 (S40 sec 1.3c, 3.4): fonts in the per-user app font folder. Each test renames a copy of
// Arial to a family that no system has, in a temp root; nothing is added to the repo.
[Collection("Views")]
public sealed class WpfFontCatalogAppRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "otx-t892-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        try { Directory.Delete(_root, true); }
        // WPF may still map a font file it has opened.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("temp font root not removed: " + ex.Message);
        }
    }

    private static string NewFamily() =>
        "Q" + new string(Guid.NewGuid().ToString("N").Take(4).Select(c => (char)('g' + Convert.ToInt32(c.ToString(), 16))).ToArray());

    // Same length as "Arial", so every offset in the font stays valid.
    private static byte[] RenamedArial(string family) => Renamed("arial.ttf", "Arial", family);

    private static byte[] Renamed(string file, string oldName, string family)
    {
        byte[] font = File.ReadAllBytes("C:/Windows/Fonts/" + file);
        foreach (Encoding enc in new[] { Encoding.BigEndianUnicode, Encoding.ASCII })
        {
            byte[] from = enc.GetBytes(oldName), to = enc.GetBytes(family);
            for (int i = 0; i <= font.Length - from.Length; i++)
                if (font.AsSpan(i, from.Length).SequenceEqual(from)) to.CopyTo(font, i);
        }
        return font;
    }

    private void Put(string relative, byte[] bytes)
    {
        string file = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);
    }

    [Fact]
    public void FontInSubfolderOfAppRoot_IsInstalled_IgnoringCaseAndSpaces()
    {
        string family = NewFamily();
        Put("Sub/a.ttf", RenamedArial(family));
        var catalog = new WpfFontCatalog(_root);

        Assert.True(catalog.IsInstalled("  " + family.ToUpperInvariant() + " "));
        Assert.True(catalog.IsInstalled(family));
    }

    [Fact]
    public void FontAddedAfterFirstCall_IsFound()
    {
        string family = NewFamily();
        var catalog = new WpfFontCatalog(_root);
        Assert.False(catalog.IsInstalled(family));

        Put("Sub/a.ttf", RenamedArial(family));

        Assert.True(catalog.IsInstalled(family));
    }

    [Fact]
    public void FoundFamily_IsRegisteredForTheRenderers_WithoutItsNeighbours()
    {
        string family = NewFamily();
        Put("Sub/a.ttf", RenamedArial(family));
        Put("Sub/OFL.txt", Encoding.ASCII.GetBytes("licence"));
        var catalog = new WpfFontCatalog(_root);

        Assert.True(catalog.IsInstalled(family));

        // GdiAnchoredText loads every file of the registered folder.
        Uri folder = WpfFontCatalog.AssetFamilies[family];
        Assert.Single(Directory.GetFiles(folder.LocalPath));
        Assert.True(catalog.IsInstalled(family));
        Assert.Equal(folder, WpfFontCatalog.AssetFamilies[family]);
        using var r = new WpfTextRasterizer();
        Bgra32Image? layer = ((ITextRasterizer)r).DrawAnchored("1888R", family, 32, 0xFFFFFFFF, false, "left");
        Assert.NotNull(layer);
        Assert.Contains(layer!.Pixels, p => (p >> 24) != 0);
    }

    [Fact]
    public void TmpFolderAndUnreadableFiles_AreSkipped()
    {
        string pending = NewFamily(), good = NewFamily();
        Put(".tmp/a.ttf", RenamedArial(pending));
        Put("Bad/broken.ttf", new byte[] { 1, 2, 3, 4 });
        Put("Good/b.ttf", RenamedArial(good));
        var catalog = new WpfFontCatalog(_root);

        Assert.False(catalog.IsInstalled(pending));
        Assert.True(catalog.IsInstalled(good));
    }

    [Fact]
    public void AppRootFont_DoesNotReplaceEmbeddedThemeAsset()
    {
        string family = NewFamily();
        byte[] font = RenamedArial(family);
        Put("Sub/a.ttf", font);
        var catalog = new WpfFontCatalog(_root);
        Assert.True(catalog.TryLoadAsset("assets/a.ttf", font, out string loaded));
        Uri embedded = WpfFontCatalog.AssetFamilies[loaded];

        Assert.True(catalog.IsInstalled(family));

        Assert.Equal(embedded, WpfFontCatalog.AssetFamilies[family]);
    }

    // T1273: two themes may carry different fonts under one asset name and family.
    private static (string Family, byte[] A, byte[] B) Twins()
    {
        string family = NewFamily() + "xx";
        return (family, Renamed("georgia.ttf", "Georgia", family), Renamed("verdana.ttf", "Verdana", family));
    }

    private static string Load(WpfFontCatalog catalog, byte[] font)
    {
        Assert.True(catalog.TryLoadAsset("assets/a.ttf", font, out string loaded));
        return loaded;
    }

    private static Bgra32Image DrawText(ITextRasterizer r, bool anchored, string family)
    {
        Bgra32Image? layer = anchored
            ? r.DrawAnchored("1888RWmgy", family, 32, 0xFFFFFFFF, false, "left")
            : r.Draw("1888RWmgy", family, 32, 0xFFFFFFFF, false);
        Assert.NotNull(layer);
        return layer!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameFamilyOtherContent_EachHandleDrawsItsOwnFont(bool anchored)
    {
        var (_, fontA, fontB) = Twins();
        var catalog = new WpfFontCatalog(_root);
        using var r = new WpfTextRasterizer();
        string a = Load(catalog, fontA);
        Bgra32Image before = DrawText(r, anchored, a);

        string b = Load(catalog, fontB);
        Bgra32Image other = DrawText(r, anchored, b);
        Bgra32Image after = DrawText(r, anchored, a);

        Assert.NotEqual(a, b);
        Assert.Equal(before.Pixels, after.Pixels);
        Assert.NotEqual(before.Pixels, other.Pixels);
    }

    [Fact]
    public void SameContentAgain_KeepsHandleFolderAndVersion_NewContentGrowsVersion()
    {
        var (family, fontA, fontB) = Twins();
        var catalog = new WpfFontCatalog(_root);
        using var r = new WpfTextRasterizer();
        string a = Load(catalog, fontA);
        Uri folder = WpfFontCatalog.AssetFamilies[a];
        int version = r.FontsVersion;

        Assert.Equal(a, Load(new WpfFontCatalog(_root), fontA));
        Assert.Equal(version, r.FontsVersion);
        Assert.Equal(folder, WpfFontCatalog.AssetFamilies[a]);
        Assert.Equal(folder, WpfFontCatalog.AssetFamilies[family]);

        Load(catalog, fontB);
        Assert.True(r.FontsVersion > version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlainFamilyName_DrawsTheLastLoadedFont(bool anchored)
    {
        var (family, fontA, fontB) = Twins();
        var catalog = new WpfFontCatalog(_root);
        using var r = new WpfTextRasterizer();
        Load(catalog, fontA);
        string b = Load(catalog, fontB);
        Load(catalog, fontA);
        string last = Load(catalog, fontB);

        Assert.Equal(b, last);
        Assert.True(r.IsInstalled(family));
        Assert.Equal(DrawText(r, anchored, last).Pixels, DrawText(r, anchored, family).Pixels);
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3, 4 })]
    [InlineData(new byte[0])]
    public void UnreadableAsset_IsRejectedAndNotRegistered(byte[] bytes)
    {
        int count = WpfFontCatalog.AssetFamilies.Count;

        Assert.False(new WpfFontCatalog(_root).TryLoadAsset("assets/a.ttf", bytes, out string family));

        Assert.Equal("", family);
        Assert.Equal(count, WpfFontCatalog.AssetFamilies.Count);
    }

    [Fact]
    public void TtcInAppRoot_IsInstalled_ThroughItsFirstFaceFamily()
    {
        // The first face of msgothic.ttc is MS Gothic; WpfFontCatalog must accept the .ttc file
        // and register its first-face family from the app root, like the import does.
        // MS Gothic is also system-installed, so IsInstalled alone proves nothing: assert that the
        // app-root lookup registered the family (IsInstalledInAppRoot runs only after the system
        // fonts miss; for a system family it is never reached, so force it via AssetFamilies).
        string ttc = "C:/Windows/Fonts/msgothic.ttc";
        Assert.True(File.Exists(ttc), "system font required by this test is missing: " + ttc);
        var firstFace = new GlyphTypeface(new Uri(ttc));
        string family = firstFace.FamilyNames.Values.First();
        Put("msgothic.ttc", File.ReadAllBytes(ttc));
        var catalog = new WpfFontCatalog(_root);

        Assert.True(catalog.IsInstalled(family));
        // The .ttc is in the app root; the catalog must find it there and register the family.
        Assert.True(catalog.IsInstalledInAppRoot(family));
        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    }

    [Fact]
    public void RegisterAppFonts_RegistersEveryFile_WithoutIsInstalled()
    {
        string first = NewFamily(), second = NewFamily();
        Put("A/a.ttf", RenamedArial(first));
        Put("A/broken.ttf", new byte[] { 1, 2, 3, 4 });
        Put("B/b.ttf", RenamedArial(second));
        var catalog = new WpfFontCatalog(_root);

        catalog.RegisterAppFonts();

        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(first));
        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(second));
    }

    [Fact]
    public void RegisterAppFonts_SkipsInstalledSystemFamily()
    {
        string family = NewFamily();
        Put("A/arial.ttf", File.ReadAllBytes("C:/Windows/Fonts/arial.ttf"));
        Put("B/b.ttf", RenamedArial(family));
        var catalog = new WpfFontCatalog(_root);
        WpfFontCatalog.AssetFamilies.TryRemove("Arial", out _);

        catalog.RegisterAppFonts();

        Assert.False(WpfFontCatalog.AssetFamilies.ContainsKey("Arial"));
        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    }

    [Fact]
    public void RegisterAppFonts_MissingRoot_DoesNothing()
    {
        new WpfFontCatalog(_root).RegisterAppFonts();

        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void ProductionEntry_UsesDefaultFontRoot_ComposeOverrideDoesNot()
    {
        Assert.Equal(MissingFontsWindow.DefaultFontsRoot, DeviceRuntimeComposer.ProductionFontRoot(null));
        Assert.Null(DeviceRuntimeComposer.ProductionFontRoot(DeviceRuntimeComposer.Compose));
    }

    [Fact]
    public void Composition_WithFontRoot_RegistersItsFonts()
    {
        string family = NewFamily();
        Put("Sub/a.ttf", RenamedArial(family));
        string settings = Directory.CreateDirectory(Path.Combine(_root, "settings")).FullName;

        using ComposedDevices devices = DeviceRuntimeComposer.Compose(FakeOptions(settings) with { AppFontRoot = _root });

        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    }

    private ComposeOptions FakeOptions(string settings) => new()
    {
        ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
        UsbEnumerator = new NoUsb(),
        SerialEnumerator = new NoSerial(),
        HidEnumerator = new NoHid(),
        SerialPortFactory = _ => throw new InvalidOperationException("no serial port in this test"),
        SettingsDir = settings,
        LibraryRoot = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName,
        Scheduler = new ManualScheduler(),
        Clock = new ZeroClock(),
        GpuVendorDevices = ComposeTestSeams.Gpu(),
    };

    [Fact]
    public void Create_PassesFontRoot_ToComposition()
    {
        string settings = Directory.CreateDirectory(Path.Combine(_root, "settings")).FullName;
        ComposeOptions? captured = null;

        using ComposedDevices devices = DeviceRuntimeComposer.Create(settings, o =>
        {
            captured = o;
            return DeviceRuntimeComposer.Compose(FakeOptions(settings));
        }, appFontRoot: _root);

        Assert.Equal(_root, captured!.AppFontRoot);
    }

    [Fact]
    public void Download_InMissingFontsWindow_RegistersTheFont() => OnSta(() =>
    {
        string family = NewFamily();
        byte[] font = RenamedArial(family);
        var window = new MissingFontsWindow("Demo", new[] { "RACE SPACE" }, new NoFonts(), _root, _ => font);
        var button = Assert.Single(Buttons(window));

        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var watch = Stopwatch.StartNew();
        while (Buttons(window).Count > 0 && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => { frame.Continue = false; });
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }

        Assert.Empty(Buttons(window));
        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    });

    [Fact]
    public void Import_InMissingFontsWindow_RegistersTheFont() => OnSta(() =>
    {
        string family = NewFamily();
        Put("original/a.ttf", RenamedArial(family));
        var window = new MissingFontsWindow("Demo", new[] { family }, new NoFonts(), Path.Combine(_root, "user"),
            _ => Array.Empty<byte>());

        Assert.Equal(1, window.ImportFrom(Path.Combine(_root, "original")));

        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    });

    private static List<Button> Buttons(DependencyObject node)
    {
        var found = new List<Button>();
        if (node is Button button && System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "Fonts.Download")
            found.Add(button);
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) found.AddRange(Buttons(child));
        return found;
    }

    private static void OnSta(Action body)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            OpenTurzx.App.Tests.Views.OffscreenGuard.Install();
            try { body(); }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            finally { OpenTurzx.App.Tests.Views.OffscreenGuard.Uninstall(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    private sealed class NoFonts : IFontCatalog
    {
        public bool IsInstalled(string family) => false;

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    private sealed class ZeroClock : ITimeSource { public long MonotonicMs => 0; }

    private sealed class NoUsb : IUsbDeviceEnumerator { public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>(); }

    private sealed class NoHid : IHidEnumerator { public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>(); }

    private sealed class NoSerial : ISerialPortEnumerator { public IEnumerable<SerialPortEntry> Enumerate() => Array.Empty<SerialPortEntry>(); }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();
        public IDisposable Every(TimeSpan period, Action tick) { _ticks.Add(tick); return new Handle(() => _ticks.Remove(tick)); }
        public void Tick() { foreach (var t in _ticks.ToArray()) t(); }
        private sealed class Handle(Action off) : IDisposable { public void Dispose() => off(); }
    }
}
