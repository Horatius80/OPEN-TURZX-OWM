// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using System.Windows.Threading;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T355 slice 1 (A-111): File.New offers the target display resolution (EditorWindow.TargetDisplay -> NewThemeDialog statics).
[Collection("Views")]
public class EditorCanvasResolutionTests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Doc() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private sealed record Shot(string Label, bool Vertical, int W, int H);

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener;
        public EditorWindow Win = null!;
        private readonly (string, int, int) _saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);

        public Rig()
        {
            Opener = new EditorWindowOpener(() => null, _ => Doc(), () => Doc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() => { Opener.OpenTheme("Alpha"); Win = Opener.Windows[0]; return true; });
        }

        // Runs File.New once; horizontal: null = leave default; ok=false cancels (window stays open).
        public Shot New(bool? horizontal, bool ok)
        {
            Shot? shot = null;
            (string Label, bool Vert) pending = ("", false);
            Ui.Invoke(() =>
            {
                Win.NewDialogFactory = () =>
                {
                    var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
                    d.Loaded += (_, _) =>
                    {
                        ((TextBox)d.FindName("NameBox")).Text = "NewT";
                        if (horizontal is { } h) ((RadioButton)d.FindName(h ? "OrientH" : "OrientV")).IsChecked = true;
                        var label = ((TextBlock)d.FindName("DeviceLabel")).Text;
                        var vert = ((RadioButton)d.FindName("OrientV")).IsChecked == true;
                        var btn = (Button)d.FindName(ok ? "OkBtn" : "CancelBtn");
                        ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)!).Invoke();
                        pending = (label, vert);
                    };
                    d.Closed += (_, _) => shot = new Shot(pending.Label, pending.Vert, d.ThemeWidth, d.ThemeHeight);
                    return d;
                };
                var b = (Button)Find(Win, "Edt.New")!;
                ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            // T1599: the peer Invoke only queues the click (Input priority); wait on that dispatcher below it, not on a wall clock.
            Ui.Invoke(() => { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); return true; });
            Assert.NotNull(shot);
            return shot!;
        }

        public void Dispose()
        {
            Ui.Invoke(() => { Opener.CloseAll(); return true; });
            Ui.Dispose();
            (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = _saved;
        }
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    private static void Target(Rig r, string n, int w, int h) => r.Ui.Invoke(() => { r.Win.TargetDisplay = (n, w, h); return true; });

    [Fact]
    public void Vertical88inch_LabelDefaultVertical_OkIs480x1920()
    {
        using var r = new Rig();
        Target(r, "88inch", 480, 1920);
        var s = r.New(null, true);
        Assert.Equal("88inch - 480 x 1920", s.Label);
        Assert.True(s.Vertical);
        Assert.Equal((480, 1920), (s.W, s.H));
    }

    [Fact]
    public void Vertical88inch_HorizontalRadio_Swaps_1920x480()
    {
        using var r = new Rig();
        Target(r, "88inch", 480, 1920);
        var s = r.New(true, true);
        Assert.Equal((1920, 480), (s.W, s.H));
    }

    [Fact]
    public void Display8inch_OkDefault800x1280_HorizontalPair1280x800()
    {
        using (var r = new Rig())
        {
            Target(r, "8inch", 800, 1280);
            var s = r.New(null, true);
            Assert.Equal((800, 1280), (s.W, s.H));
        }
        using (var r = new Rig())
        {
            Target(r, "8inch", 800, 1280);
            var s = r.New(true, true);
            Assert.Equal((1280, 800), (s.W, s.H));
        }
    }

    [Fact]
    public void Square34inch_BothOrientations480x480()
    {
        foreach (var horizontal in new bool?[] { null, true, false })
        {
            using var r = new Rig();
            Target(r, "34inch", 480, 480);
            var s = r.New(horizontal, true);
            Assert.Equal((480, 480), (s.W, s.H));
        }
    }

    [Fact]
    public void NullTargetDisplay_StaticsUnchanged_Default1920x480()
    {
        using var r = new Rig();
        NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
        var s = r.New(null, true);
        Assert.Equal("TURZX - 1920 x 480", s.Label);
        Assert.False(s.Vertical);
        Assert.Equal((1920, 480), (s.W, s.H));
    }

    [Fact]
    public void TwoConsecutiveNew_SecondUsesSecondValue_SetAfterWindowOpen()
    {
        using var r = new Rig();
        Target(r, "88inch", 480, 1920);
        Assert.Equal("88inch - 480 x 1920", r.New(null, false).Label);
        Target(r, "8inch", 800, 1280);
        Assert.Equal("8inch - 800 x 1280", r.New(null, false).Label);
    }

    // T600: the opener seam feeds TargetDisplay per Show; the shell resolves it from the selected device.
    private static (string, int, int)? Read(Rig r, int index) => r.Ui.Invoke(() => r.Opener.Windows[index].TargetDisplay);

    [Fact]
    public void Opener_NoLookup_TargetDisplayNull()
    {
        using var r = new Rig();
        Assert.Null(Read(r, 0));
    }

    [Fact]
    public void Opener_LookupValue_AssignedOnEveryShow_NotCached()
    {
        using var r = new Rig();
        (string, int, int)? current = ("88inch", 480, 1920);
        // user decision 2026-12-26: only one editor window, so each show is read before the next one replaces it.
        r.Ui.Invoke(() => { r.Opener.TargetDisplayLookup = () => current; r.Opener.OpenNew(); return true; });
        Assert.Equal(("88inch", 480, 1920), Read(r, 0));
        r.Ui.Invoke(() => { current = ("8inch", 800, 1280); r.Opener.OpenTheme("Beta"); return true; });
        Assert.Equal(("8inch", 800, 1280), Read(r, 0));
        r.Ui.Invoke(() => { current = null; r.Opener.OpenNew(); return true; });
        Assert.Null(Read(r, 0));
    }

    [Fact]
    public void Opener_Lookup_FeedsNewDialog_AndReplacingWindow()
    {
        using var r = new Rig();
        r.Ui.Invoke(() =>
        {
            r.Opener.TargetDisplayLookup = () => ("8inch", 800, 1280);
            r.Opener.OpenNew();
            r.Win = r.Opener.Windows[^1];
            return true;
        });
        Assert.Equal("8inch - 800 x 1280", r.New(null, false).Label);
        var replaced = r.Ui.Invoke(() =>
        {
            r.Win.ReplaceRequested!(Doc(), "");
            return r.Opener.Windows[^1].TargetDisplay;
        });
        Assert.Equal(("8inch", 800, 1280), replaced);
    }

    // T975 (RED): the composed host wires opener.ExtraSensorsSource lazily to the composed extra sensor provider.
    [Fact]
    public void ComposedDevices_Opener_ExtraSensorsSource_ReturnsComposedSensors()
    {
        var dir = Directory.CreateTempSubdirectory("t975-").FullName;
        try
        {
            var settings = Directory.CreateDirectory(Path.Combine(dir, "settings")).FullName;
            var scheduler = new ManualScheduler();
            var clock = new FixedClockSource();
            using ComposedDevices devices = DeviceRuntimeComposer.Compose(new ComposeOptions
            {
                ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
                UsbEnumerator = new NoUsb(),
                SerialEnumerator = new OneSerial(),
                HidEnumerator = new NoHid(),
                SerialPortFactory = _ => new PanelPort(),
                SettingsDir = settings,
                LibraryRoot = Directory.CreateDirectory(Path.Combine(dir, "library")).FullName,
                Scheduler = scheduler,
                Clock = clock,
                GpuVendorDevices = ComposeTestSeams.Gpu(),
            });
            // Stronger case: a provider over a fake source (fan status Ok) must surface its Sensors per call.
            devices.ExtraSensors = new OpenTurzx.Core.Telemetry.Providers.ExtraSensorProvider(new OneExtraSensor());

            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(settings, "en", noActivate: true, autostart: null, devices, useRealLibrary: false);
                var main = (MainWindow)typeof(MainWindowHost).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null)!;
                var opener = main.EditorOpener!;
                typeof(EditorWindowOpener).GetProperty(nameof(EditorWindowOpener.BeforeShow))!.SetValue(opener, (Action<Window>)UiSession.PlaceOffscreen);
                try
                {
                    opener.OpenNew();
                    var w = opener.Windows[^1];
                    Assert.NotNull(w);
                    Assert.NotNull(opener.ExtraSensorsSource);
                    var rows = opener.ExtraSensorsSource!.Invoke();
                    Assert.NotNull(rows);
                    Assert.Equal(new[] { new OpenTurzx.Core.Telemetry.Providers.ExtraSensor("t1", "Temp 1", "extra.t1", "°C", true) }, rows);
                }
                finally { opener.CloseAll(); main.Close(); }
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // T975 (RED): a host without composed devices wires nothing; the editor opens as today (window falls back to empty list).
    [Fact]
    public void ComposedDevices_Opener_NoDevices_ExtraSensorsSourceNull()
    {
        var dir = Directory.CreateTempSubdirectory("t975-none-").FullName;
        try
        {
            var settings = Directory.CreateDirectory(Path.Combine(dir, "settings")).FullName;
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(settings, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);
                var main = (MainWindow)typeof(MainWindowHost).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null)!;
                var opener = main.EditorOpener!;
                typeof(EditorWindowOpener).GetProperty(nameof(EditorWindowOpener.BeforeShow))!.SetValue(opener, (Action<Window>)UiSession.PlaceOffscreen);
                try
                {
                    opener.OpenNew();
                    var w = opener.Windows[^1];
                    Assert.NotNull(w);
                    Assert.Null(opener.ExtraSensorsSource);
                }
                finally { opener.CloseAll(); main.Close(); }
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // T975 edge case: composed devices but no PawnIO/helper -> provider over EmptyExtraSource -> empty list, never null, never throws.
    [Fact]
    public void ComposedDevices_Opener_NoHelper_ExtraSensorsSourceEmpty()
    {
        var dir = Directory.CreateTempSubdirectory("t975-empty-").FullName;
        try
        {
            var settings = Directory.CreateDirectory(Path.Combine(dir, "settings")).FullName;
            var scheduler = new ManualScheduler();
            var clock = new FixedClockSource();
            using ComposedDevices devices = DeviceRuntimeComposer.Compose(new ComposeOptions
            {
                ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
                UsbEnumerator = new NoUsb(),
                SerialEnumerator = new OneSerial(),
                HidEnumerator = new NoHid(),
                SerialPortFactory = _ => new PanelPort(),
                SettingsDir = settings,
                LibraryRoot = Directory.CreateDirectory(Path.Combine(dir, "library")).FullName,
                Scheduler = scheduler,
                Clock = clock,
                GpuVendorDevices = ComposeTestSeams.Gpu(),
                PawnIoProbe = () => false, // no PawnIO/helper -> EmptyExtraSource path
            });
            Assert.NotNull(devices.ExtraSensors); // provider exists even without the helper
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(settings, "en", noActivate: true, autostart: null, devices, useRealLibrary: false);
                var main = (MainWindow)typeof(MainWindowHost).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null)!;
                var opener = main.EditorOpener!;
                typeof(EditorWindowOpener).GetProperty(nameof(EditorWindowOpener.BeforeShow))!.SetValue(opener, (Action<Window>)UiSession.PlaceOffscreen);
                try
                {
                    opener.OpenNew();
                    var w = opener.Windows[^1];
                    Assert.NotNull(w);
                    Assert.NotNull(opener.ExtraSensorsSource);
                    Assert.NotNull(opener.ExtraSensorsSource!.Invoke());
                    Assert.Empty(opener.ExtraSensorsSource!.Invoke());
                }
                finally { opener.CloseAll(); main.Close(); }
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Shell_SelectedDevice_EditorGetsItsPanelResolution_NoSelectionNull()
    {
        var dir = Directory.CreateTempSubdirectory("t600-").FullName;
        try
        {
            var settings = Directory.CreateDirectory(Path.Combine(dir, "settings")).FullName;
            var scheduler = new ManualScheduler();
            var clock = new FixedClockSource();
            using ComposedDevices devices = DeviceRuntimeComposer.Compose(new ComposeOptions
            {
                ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
                UsbEnumerator = new NoUsb(),
                SerialEnumerator = new OneSerial(),
                HidEnumerator = new NoHid(),
                SerialPortFactory = _ => new PanelPort(),
                SettingsDir = settings,
                LibraryRoot = Directory.CreateDirectory(Path.Combine(dir, "library")).FullName,
                Scheduler = scheduler,
                Clock = clock,
                GpuVendorDevices = ComposeTestSeams.Gpu(),
            });
            devices.Runtime.StartDiscovery();
            for (int i = 0; i < 3; i++) { clock.MonotonicMs += 1000; scheduler.Tick(); }

            using var ui = UiSession.OnApplicationThread();
            var (selected, none) = ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(settings, "en", noActivate: true, autostart: null, devices, useRealLibrary: false);
                var main = (MainWindow)typeof(MainWindowHost).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null)!;
                var opener = main.EditorOpener!;
                typeof(EditorWindowOpener).GetProperty(nameof(EditorWindowOpener.BeforeShow))!.SetValue(opener, (Action<Window>)UiSession.PlaceOffscreen);
                try
                {
                    var model = (ShellModel)main.DataContext;
                    model.Devices.Select(0);
                    Assert.NotNull(model.Devices.SelectedDeviceId);
                    opener.OpenNew();
                    var withDevice = opener.Windows[^1].TargetDisplay;
                    model.Devices.Select(-1);
                    opener.OpenNew();
                    return (withDevice, opener.Windows[^1].TargetDisplay);
                }
                finally { opener.CloseAll(); main.Close(); }
            });

            var panel = DisplayModelTable.ByName("5inch")!;
            Assert.Equal((panel.Name, panel.Width, panel.Height), selected);
            Assert.Null(none);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // T601: the main window's "new theme" name dialog offers the same target display.
    private static string MainNewThemeLabel(Func<(string, int, int)?>? lookup)
    {
        var dir = Directory.CreateTempSubdirectory("t601-").FullName;
        var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
        try
        {
            (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = ("TURZX", 1920, 480);
            using var ui = UiSession.OnApplicationThread();
            return ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(dir, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);
                var main = (MainWindow)typeof(MainWindowHost).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null)!;
                try
                {
                    UiSession.PlaceOffscreen(main);
                    main.Show(); // a dialog Owner must have been shown
                    main.EditorOpener!.TargetDisplayLookup = lookup;
                    var label = "";
                    main.NameDialogShower = w => label = ((TextBlock)w.FindName("DeviceLabel")).Text;
                    ((ShellModel)main.DataContext).Themes.MenuNewCommand.Execute(null);
                    return label;
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved;
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("8inch", 800, 1280)]
    [InlineData("88inch", 480, 1920)]
    public void MainWindow_NewTheme_OffersSelectedDisplay(string name, int width, int height) =>
        Assert.Equal($"{name} - {width} x {height}", MainNewThemeLabel(() => (name, width, height)));

    [Fact]
    public void MainWindow_NewTheme_NoLookup_KeepsDefault() =>
        Assert.Equal("TURZX - 1920 x 480", MainNewThemeLabel(null));

    [Fact]
    public void MainWindow_NewTheme_LookupNull_KeepsDefault() =>
        Assert.Equal("TURZX - 1920 x 480", MainNewThemeLabel(() => null));

    private sealed class PanelPort : ISerialPort
    {
        private readonly Queue<byte[]> _replies = new();
        public bool Open(SerialPortSettings settings) => true;
        public void Close() { }
        public bool Write(byte[] data, int timeoutMs)
        {
            if (data.Length > 0 && data[0] == 0x01) _replies.Enqueue(Encoding.UTF8.GetBytes("x chs_5inch.dev1 rom1.92"));
            return true;
        }
        public byte[] Read(int length, int timeoutMs) => _replies.Count > 0 ? _replies.Dequeue() : Array.Empty<byte>();
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();
        public IDisposable Every(TimeSpan period, Action tick) { _ticks.Add(tick); return new Handle(() => _ticks.Remove(tick)); }
        public void Tick() { foreach (var t in _ticks.ToArray()) t(); }
        private sealed class Handle(Action off) : IDisposable { public void Dispose() => off(); }
    }

    private sealed class FixedClockSource : ITimeSource { public long MonotonicMs { get; set; } }

    private sealed class NoUsb : IUsbDeviceEnumerator { public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>(); }

    private sealed class NoHid : IHidEnumerator { public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>(); }

    private sealed class OneSerial : ISerialPortEnumerator
    {
        public IEnumerable<SerialPortEntry> Enumerate() => new[] { new SerialPortEntry("COM7", @"USB\VID_1D6B&PID_0106\5&1A2B3C&0&2") };
    }

    // T975: fake extra sensor source; the fixture row must survive the provider's IsExtraSensor filter.
    private sealed class OneExtraSensor : OpenTurzx.Core.Telemetry.Providers.IExtraSensorSource
    {
        public IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.ExtraSensor> Sensors { get; } =
            new[] { new OpenTurzx.Core.Telemetry.Providers.ExtraSensor("t1", "Temp 1", "extra.t1", "°C", true) };
    }
}
