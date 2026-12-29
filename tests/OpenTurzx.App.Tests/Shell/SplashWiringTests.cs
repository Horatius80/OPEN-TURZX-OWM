// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Fonts;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Shell;
using Xunit;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Shell;

// T832: splash startup wiring (SPLASH slice E). Off-screen only, fake tray/window/device.
[Collection("Views")]
public sealed class SplashWiringTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();
    private readonly UiSession _ui = new();

    // A splash lives on its own thread, so Application.Windows cannot see it; its Loaded event is visible from any thread.
    private static int _splashesLoaded;

    static SplashWiringTests() => EventManager.RegisterClassHandler(typeof(SplashWindow), FrameworkElement.LoadedEvent,
        new RoutedEventHandler((_, _) => Interlocked.Increment(ref _splashesLoaded)));

    public void Dispose()
    {
        foreach (var suffix in _suffixes)
        {
            using var client = Client(suffix);
            client.Send("EXIT");
        }

        _ui.Dispose();
        foreach (var dir in _dirs)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                else if (File.Exists(dir)) File.Delete(dir);
            }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Splash_FollowsStartupSteps_AndClosesWhenAllFiveAreDone()
    {
        var p = new Probe();
        var sensors = new TaskCompletionSource<bool>();
        var fractions = new List<double>();
        p.TrayStarted = () => fractions.Add(p.Progress!.Fraction);
        p.DiscoveryStarted = () => fractions.Add(p.Progress!.Fraction);

        Assert.Equal(0, Run(p, NewSuffix(), sensors));

        Assert.Equal(new[] { 0.2, 0.4 }, fractions);
        Assert.Equal(1, p.Created);
        Assert.False(p.Closed);
        Assert.Equal(0.8, p.Progress!.Fraction);

        sensors.SetResult(false);

        Assert.True(WaitUntil(() => p.Closed), "splash stayed open after the last step");
        Assert.True(p.Progress.IsComplete);
    }

    [Fact]
    public void Splash_ClosesWhenStartupThrows()
    {
        var p = new Probe { DiscoveryStarted = () => throw new InvalidOperationException("boom") };

        Assert.Throws<InvalidOperationException>(() => Run(p, NewSuffix(), new TaskCompletionSource<bool>()));

        Assert.Equal(1, p.Created);
        Assert.True(WaitUntil(() => p.Closed), "splash stayed open after a startup error");
    }

    [Fact]
    public void Splash_ClosesOnExit()
    {
        var p = new Probe();
        var suffix = NewSuffix();
        Assert.Equal(0, Run(p, suffix, new TaskCompletionSource<bool>()));
        Assert.False(p.Closed);

        using var client = Client(suffix);
        Assert.Equal("OK", client.Send("EXIT").Reply);

        Assert.True(WaitUntil(() => p.Closed), "splash stayed open after Exit");
    }

    [Fact]
    public void Splash_ClosesAtTheTimeLimit_WhenAStepNeverEnds()
    {
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMilliseconds(200));

        _ui.Invoke(() => { splash.Show(); splash.Complete(StartupStep.Settings); return true; });

        Assert.True(WaitUntil(() => p.Closed), "splash stayed open past the time limit");
        Assert.False(p.Progress!.IsComplete);
    }

    [Fact]
    public void Controller_IgnoresWorkAfterClose_AndShowsOnlyOnce()
    {
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMinutes(1));

        _ui.Invoke(() =>
        {
            splash.Show();
            splash.Show();
            splash.Close();
            splash.Close();
            splash.Show();
            splash.Complete(StartupStep.Devices);
            return true;
        });

        Assert.Equal(1, p.Created);
        Assert.True(p.Closed);
        Assert.Equal(0d, p.Progress!.Fraction);
        Assert.True(p.Window!.Dispatcher.Thread.Join(Limit), "the splash thread stayed alive after Close");
    }

    [Fact]
    public void Splash_FailureDoesNotBreakStartup()
    {
        var splash = new SplashController((_, _) => throw new InvalidOperationException("boom"), () => k => k, TimeSpan.FromMinutes(1));

        _ui.Invoke(() =>
        {
            splash.Show();
            splash.Complete(StartupStep.Devices);
            splash.Close();
            return true;
        });
    }

    [Fact]
    public void Splash_DoesNotBecomeTheApplicationMainWindow()
    {
        using var app = UiSession.OnApplicationThread();
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMinutes(1));

        var mainIsSplash = app.Invoke(() =>
        {
            Application.Current.MainWindow = null;
            splash.Show();
            var taken = Application.Current.MainWindow is SplashWindow;
            splash.Close();
            return taken;
        });

        Assert.Equal(1, p.Created);
        Assert.False(mainIsSplash, "the splash took Application.MainWindow");
    }

    [Fact]
    public void SecondInstance_NeverShowsSplash()
    {
        var suffix = NewSuffix();
        Assert.Equal(0, Run(new Probe(), suffix, new TaskCompletionSource<bool>()));
        var second = new Probe();

        Assert.Equal(0, Run(second, suffix, new TaskCompletionSource<bool>()));

        Assert.Equal(0, second.Created);
    }

    [Fact]
    public void SettingsFailure_NeverShowsSplash()
    {
        var p = new Probe();
        var file = NewDir();
        File.WriteAllText(file, "not a folder");

        Assert.Equal(2, Run(p, NewSuffix(), new TaskCompletionSource<bool>(), dir: file));

        Assert.Equal(0, p.Created);
    }

    [Fact]
    public void SuffixModeWithoutFactory_ShowsNoSplash()
    {
        using var app = UiSession.OnApplicationThread();
        var p = new Probe();
        var overrides = Overrides(p, NewSuffix(), new TaskCompletionSource<bool>(), factory: false);

        var loadedBefore = Volatile.Read(ref _splashesLoaded);

        app.Invoke(() =>
        {
            Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, overrides));
            return true;
        });

        Assert.Equal(0, Volatile.Read(ref _splashesLoaded) - loadedBefore);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AutostartRun_ShowsSplashOnlyWithMsgOnBoot(bool msgOnBoot, int expected)
    {
        var p = new Probe();
        var dir = NewDir();
        var store = new SettingsStore(dir);
        Directory.CreateDirectory(dir);
        store.Load();
        store.Model.Set("shell.msgOnBoot", msgOnBoot);
        store.Save();

        Assert.Equal(0, Run(p, NewSuffix(), new TaskCompletionSource<bool>(), dir, "--autostart"));

        Assert.Equal(expected, p.Created);
    }

    [Fact]
    public void Splash_ClosesAtTheTimeLimit_WhileTheUiThreadIsBlocked()
    {
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMilliseconds(200));

        var closedWhileBlocked = _ui.Invoke(() =>
        {
            splash.Show();
            // Thread.Sleep does not pump messages, so nothing queued to this thread can close the splash.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!p.Closed && clock.Elapsed < Limit) Thread.Sleep(10);
            return p.Closed;
        });

        Assert.True(closedWhileBlocked, "the time limit needed the blocked UI thread");
    }

    // App.xaml fonts live in the application resources, owned by the app thread; the splash thread must still resolve them.
    [Fact]
    public void Splash_ResolvesTheBundledFontsOnItsOwnThread()
    {
        using var app = UiSession.OnApplicationThread();
        app.Invoke(() =>
        {
            foreach (var key in new[] { "TitleFont", "BodyFontRegular" })
                Application.Current.Resources[key] = new System.Windows.Media.FontFamily(BundledFontTests.AppXamlUri, BundledFontTests.FontResource(key));
            return true;
        });
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMinutes(1));
        _ui.Invoke(() => { splash.Show(); return true; });

        var faces = p.Window!.Dispatcher.Invoke(() => new[] { "BrandText", "StepText" }.Select(name =>
        {
            var text = (TextBlock)p.Window.FindName(name);
            var face = new System.Windows.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
            return face.TryGetGlyphTypeface(out var glyphs) ? string.Join(",", glyphs.Win32FamilyNames.Values) : "";
        }).ToArray());
        splash.Close();

        Assert.Contains("Audiowide", faces[0]);
        Assert.Contains("RobotoCondensed Book", faces[1]);
    }

    // The app thread may rewrite its resources at any time, so the splash thread must never look into them.
    [Fact]
    public void Splash_NeverReadsApplicationResources()
    {
        using var app = UiSession.OnApplicationThread();
        app.Invoke(() =>
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(FrameworkElement.TagProperty, "app"));
            Application.Current.Resources[typeof(TextBlock)] = style;
            foreach (var key in new[] { "TitleFont", "BodyFontRegular" })
                Application.Current.Resources[key] = new System.Windows.Media.FontFamily("Arial");
            return true;
        });
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMinutes(1));
        _ui.Invoke(() => { splash.Show(); return true; });

        var seen = p.Window!.Dispatcher.Invoke(() => new[] { "BrandText", "OpenText", "OwmText", "CategoryText", "StepText", "VersionText", "CpuChipText", "TempChipText" }.Select(name =>
        {
            var text = (TextBlock)p.Window.FindName(name);
            return (name, text.Tag, Font: text.FontFamily.Source);
        }).ToArray());
        splash.Close();

        Assert.All(seen, s =>
        {
            Assert.Null(s.Tag);
            Assert.NotEqual("Arial", s.Font);
        });
    }

    // The frame must stay on screen while startup blocks the UI thread.
    [Fact]
    public void Splash_IsPaintedWhileTheUiThreadIsBlocked()
    {
        var p = new Probe();
        var splash = Controller(p, TimeSpan.FromMinutes(1));
        Bitmap? picture = null;
        var printed = false;
        using var captured = new ManualResetEventSlim(false);

        var capturedWhileBlocked = _ui.Invoke(() =>
        {
            splash.Show();
            // The handle belongs to the window's own thread.
            var hwnd = p.Window!.Dispatcher.Invoke(() => new WindowInteropHelper(p.Window!).Handle);
            var thread = new Thread(() =>
            {
                Thread.Sleep(500);
                GetWindowRect(hwnd, out var r);
                picture = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
                using (var g = Graphics.FromImage(picture))
                {
                    var hdc = g.GetHdc();
                    // On the hidden desktop the first call only makes the window repaint into a capturable surface.
                    PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                    Thread.Sleep(200);
                    printed = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                    g.ReleaseHdc(hdc);
                }

                captured.Set();
            }) { IsBackground = true };
            thread.Start();

            // Thread.Sleep does not pump messages, unlike a managed wait on an STA thread.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!captured.IsSet && clock.Elapsed < Limit) Thread.Sleep(10);
            var done = captured.IsSet;
            splash.Close();
            return done;
        });

        Assert.True(capturedWhileBlocked, "capture needed the blocked UI thread");
        Assert.True(printed, "PrintWindow failed");
        using (picture)
        {
            // Design points (500 DIP square): lower area and monitor body.
            var scale = picture!.Width / 500d;
            AssertColor(picture, scale, 20, 420, Color.FromArgb(0x19, 0x1C, 0x23));
            AssertColor(picture, scale, 97, 120, Color.FromArgb(0x07, 0x08, 0x0E));
        }
    }

    private static void AssertColor(Bitmap picture, double scale, int x, int y, Color expected)
    {
        var actual = picture.GetPixel((int)(x * scale), (int)(y * scale));
        Assert.True(Math.Abs(actual.R - expected.R) <= 3 && Math.Abs(actual.G - expected.G) <= 3 && Math.Abs(actual.B - expected.B) <= 3,
            $"pixel ({x},{y}) is {actual}, expected {expected}");
    }

    private const uint PW_RENDERFULLCONTENT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private SplashController Controller(Probe p, TimeSpan limit) => new(p.CreateSplash, () => k => k, limit);

    private int Run(Probe p, string suffix, TaskCompletionSource<bool> sensors, string? dir = null, params string[] extra)
    {
        var args = new[] { "--settings-dir", dir ?? NewDir(), "--no-activate" }.Concat(extra).ToArray();
        var overrides = Overrides(p, suffix, sensors, factory: true);
        return _ui.Invoke(() => AppBootstrap.Run(args, overrides));
    }

    private static BootstrapOverrides Overrides(Probe p, string suffix, TaskCompletionSource<bool> sensors, bool factory) => new()
    {
        InstanceSuffix = suffix,
        TrayFactory = _ => p,
        WindowHostFactory = _ => p,
        DeviceRuntimeFactory = _ => p,
        SensorReadyGateFactory = _ => () => sensors.Task,
        SplashFactory = factory ? p.CreateSplash : null,
    };

    // Pumps the UI dispatcher between polls: Close and the time limit arrive through it.
    private bool WaitUntil(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!_ui.Invoke(condition))
        {
            if (clock.Elapsed > Limit) return false;
            Thread.Sleep(20);
        }

        return true;
    }

    private static SingleInstance Client(string suffix) =>
        new(SingleInstance.DefaultMutexName + suffix, SingleInstance.BuildPipeName() + suffix);

    private string NewSuffix()
    {
        var s = "." + Guid.NewGuid().ToString("N");
        _suffixes.Add(s);
        return s;
    }

    private string NewDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ot-t832-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(d);
        return d;
    }

    private sealed class Probe : ITrayHost, IMainWindowHost, IDeviceRuntime
    {
        public int Created;
        public volatile bool Closed;
        public Window? Window;
        public StartupProgress? Progress;
        public Action? TrayStarted;
        public Action? DiscoveryStarted;

        public Window CreateSplash(StartupProgress progress, Func<string, string> loc)
        {
            Created++;
            Progress = progress;
            Window = new SplashWindow(progress, loc);
            UiSession.PlaceOffscreen(Window);
            // The hidden test desktop is not composited: hardware frames never reach a window there, so a capture is black
            // even for a plain window on an idle thread. Software frames do reach it.
            // Hardware rendering of the splash is therefore not covered by these tests.
            Window.SourceInitialized += (s, _) =>
                ((HwndSource)PresentationSource.FromVisual((Window)s!)!).CompositionTarget!.RenderMode = RenderMode.SoftwareOnly;
            Window.Closed += (_, _) => Closed = true;
            return Window;
        }

        void ITrayHost.Start() => TrayStarted?.Invoke();
        public void Remove() { }
        public void Show() { }
        public void Hide() { }
        public void StartDiscovery() => DiscoveryStarted?.Invoke();
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }
}
