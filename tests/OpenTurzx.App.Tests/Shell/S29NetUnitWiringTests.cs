// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S29 (RED): net.unitMode applies live everywhere (Info, SysInfo, device render, editor preview), no restart.
// Missing seams are reported by reflection existence asserts so the App.Tests project still compiles.
// Hidden desktop only: MainWindowHost is composed with noActivate=true; no input APIs, no screen capture.
[Collection("Views")]
public sealed class S29NetUnitWiringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s29wire-" + Guid.NewGuid().ToString("N"));

    public S29NetUnitWiringTests()
    {
        Directory.CreateDirectory(_dir);
        // The hooks are app-global: a host composed by an earlier test may have left them set.
        // MainWindow hides instead of closing (MainWindow.xaml.cs:240), so the Closed cleanup in
        // Adapters.cs:409 never runs; tests must reset the seams themselves (T403 pattern).
        ResetEditorHooks();
    }

    public void Dispose()
    {
        ResetEditorHooks();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void ResetEditorHooks()
    {
        EditorWindow.LibrarySave = null;
        EditorWindow.LibraryReload = null;
        EditorWindow.LibraryAdd = null;
        EditorWindow.LibraryFreeName = null;
        ThemeThumbnails.NetUnitSource = () => NetUnitMode.Bytes;
        EditorWindow.PreviewRefresh = null;
    }

    // 1. Startup: persisted net.unitMode=bits reaches Info and SysInfo VMs.
    [Fact]
    public void S29_Startup_InfoAndSysInfoVms_ReadBitsFromSettings()
    {
        SeedNetMode(_dir, "bits");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            MainWindowHost host = ComposeHost(_dir);
            host.Show();

            InfoViewModel? info = FindInstance<InfoViewModel>(host);
            SysInfoViewModel? sys = FindInstance<SysInfoViewModel>(host);
            Assert.True(info is not null, "seam missing: InfoViewModel not reachable from MainWindowHost graph (MainWindow.xaml.cs:341 AttachInfo)");
            Assert.True(sys is not null, "seam missing: SysInfoViewModel not reachable from MainWindowHost graph (MainWindow.xaml.cs:351 AttachInfo)");
            Assert.Equal(NetUnitMode.Bits, info!.NetUnitMode);
            Assert.Equal(NetUnitMode.Bits, sys!.NetUnitMode);
            return true;
        });
    }

    // 2. Live: SettingsViewModel.NetUnitMode -> Bits after start switches Info and SysInfo VMs immediately.
    [Fact]
    public void S29_SettingsBitsAfterStart_SwitchesInfoAndSysInfoVmsLive()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            MainWindowHost host = ComposeHost(_dir);
            host.Show();

            SettingsViewModel? settings = FindInstance<SettingsViewModel>(host);
            InfoViewModel? info = FindInstance<InfoViewModel>(host);
            SysInfoViewModel? sys = FindInstance<SysInfoViewModel>(host);
            Assert.True(settings is not null, "seam missing: SettingsViewModel not reachable from MainWindowHost graph");
            Assert.True(info is not null, "seam missing: InfoViewModel not reachable from MainWindowHost graph");
            Assert.True(sys is not null, "seam missing: SysInfoViewModel not reachable from MainWindowHost graph");
            Assert.Equal(NetUnitMode.Bytes, info!.NetUnitMode);

            settings!.NetUnitMode = NetUnitMode.Bits;

            Assert.Equal(NetUnitMode.Bits, info.NetUnitMode);
            Assert.Equal(NetUnitMode.Bits, sys!.NetUnitMode);
            return true;
        });
    }

    // 3. Device render: DeviceRuntimeComposer (Adapters.cs:584 new OpenThemeRenderer) needs a live net unit source.
    [Fact]
    public void S29_DeviceRender_HasLiveNetUnitSource_ForNetDownLabel()
    {
        MemberInfo[] seam = typeof(ComposedDevices)
            .GetMembers(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name.Contains("NetUnit", StringComparison.Ordinal) || m.Name.Contains("NetMode", StringComparison.Ordinal))
            .ToArray();

        Assert.True(seam.Length > 0,
            "seam missing: DeviceRuntimeComposer live net unit source (Adapters.cs:584 new OpenThemeRenderer() NetMode stays default Bytes; net.down 1536 must render MiB/s and switch to Mb/s after setting change)");
    }

    // 4. Editor preview: PreviewRenderer (PreviewRenderer.cs:16) needs the current net unit setting.
    [Fact]
    public void S29_EditorPreview_HasLiveNetUnitSource()
    {
        MemberInfo[] seam = typeof(PreviewRenderer)
            .GetMembers(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name.Contains("NetUnit", StringComparison.Ordinal) || m.Name.Contains("NetMode", StringComparison.Ordinal))
            .ToArray();

        Assert.True(seam.Length > 0,
            "seam missing: PreviewRenderer net unit source (no NetUnit/NetMode member on PreviewRenderer; PreviewRenderer.cs:16 new OpenThemeRenderer default Bytes; EditorWindow.xaml.cs:56,495 RenderGeometryContext without NetMode)");
    }

    // 5. Isolation: the composed host wires the app-global EditorWindow hooks; Dispose() must clear
    // all four so later suites do not inherit live hooks (window never closes: MainWindow.xaml.cs:240 hides).
    [Fact]
    public void S29_Dispose_ClearsAllEditorWindowHooks()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Assert.Null(EditorWindow.LibrarySave);
            MainWindowHost host = ComposeHost(_dir);
            host.Show();
            Assert.NotNull(EditorWindow.LibrarySave);

            Dispose(); // safe to call twice
            Dispose();

            Assert.Null(EditorWindow.LibrarySave);
            Assert.Null(EditorWindow.LibraryReload);
            Assert.Null(EditorWindow.LibraryAdd);
            Assert.Null(EditorWindow.PreviewRefresh);
            return true;
        });
    }

    // T1114: the option drives the shown gallery and device-detail pictures, live, without a placeholder flash.
    [Fact]
    public void T1114_ChangingNetUnit_ReloadsGalleryAndDetailPictures()
    {
        using var theme = new FolderTheme(Path.Combine(_dir, "theme"));
        using var ui = UiSession.OnApplicationThread();
        var (settings, shell) = ui.Invoke(() => Gallery(NetUnitMode.Bytes));
        ThemeItem item = ui.Invoke(() => shell.ActiveThemeItem!);
        WaitFor(() => ui.Invoke(() => item.Thumbnail != ThemeThumbnails.PlaceholderImage), "gallery picture not loaded");
        var seen = new List<string> { ui.Invoke(() => PictureHash(item)) };

        foreach (NetUnitMode mode in new[] { NetUnitMode.Bits, NetUnitMode.Bits1024, NetUnitMode.Bytes1000 })
        {
            ui.Invoke<bool>(() =>
            {
                settings.NetUnitMode = mode;
                Assert.NotSame(ThemeThumbnails.PlaceholderImage, item.Thumbnail); // old picture stays while loading
                return true;
            });
            WaitFor(() => ui.Invoke(() => !seen.Contains(PictureHash(item))), "picture not reloaded for " + mode);
            seen.Add(ui.Invoke(() => PictureHash(item)));
        }

        ui.Invoke<bool>(() => { settings.NetUnitMode = NetUnitMode.Bytes; return true; });
        WaitFor(() => ui.Invoke(() => PictureHash(item) == seen[0]), "first picture not restored");
        // The device detail shows the active item's picture.
        Assert.True(ui.Invoke(() => ReferenceEquals(shell.ActiveThemeItem, item)));
    }

    // T1114: the gallery is built before the window wires the option, so a persisted mode needs a reload.
    [Fact]
    public void T1114_PersistedNetUnit_GalleryUsesItAtStartup()
    {
        using var theme = new FolderTheme(Path.Combine(_dir, "theme"));
        using var ui = UiSession.OnApplicationThread();
        ThemeItem reference = ui.Invoke(() =>
        {
            var created = new ThemeItem(0, "reference");
            ThemeThumbnails.Load(created, "reference");
            return created;
        });
        WaitFor(() => ui.Invoke(() => reference.Thumbnail != ThemeThumbnails.PlaceholderImage), "reference not loaded");
        string bytesHash = ui.Invoke(() => PictureHash(reference));

        ShellModel shell = ui.Invoke(() => Gallery(NetUnitMode.Bits).Shell);

        WaitFor(() => ui.Invoke(() => shell.ActiveThemeItem!.Thumbnail != ThemeThumbnails.PlaceholderImage
            && PictureHash(shell.ActiveThemeItem!) != bytesHash), "startup picture ignores the persisted bits mode");
    }

    // T1114: the preview stored inside the theme file stays neutral (bytes), whatever the option says.
    [Fact]
    public void T1114_SavedThemePreview_IgnoresNetUnit()
    {
        SeedNetMode(_dir, "bits");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            MainWindowHost host = ComposeHost(_dir);
            host.Show();
            byte[] underBits = SavedPreview();
            FindInstance<SettingsViewModel>(host)!.NetUnitMode = NetUnitMode.Bytes;
            Assert.Equal(underBits, SavedPreview());
            return true;
        });

        static byte[] SavedPreview()
        {
            var doc = FolderTheme.Document(withNet: true);
            doc.Preview = "preview.png";
            EditorWindow.PreviewRefresh!(doc);
            return doc.Assets["preview.png"];
        }
    }

    // The composed host has an empty theme library, so the gallery tests build the window with one theme
    // and attach Info the way MainWindowHost does. The window is never shown.
    private static (SettingsViewModel Settings, ShellModel Shell) Gallery(NetUnitMode persisted)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "lang"))) root = root.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(root!.FullName, "lang"), Setting = "en" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var source = new FakeDeviceSource();
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs) { NetUnitMode = persisted };
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = new MainWindow(new DeviceListViewModel(source, dialogs), new ThemeLibraryViewModel(source, new FakeThemeLibrary("net"), dialogs), settings, weather, loc);
        window.AttachInfo(new EngineInfoSource(null), new DispatcherUiTick(), settings);
        return (settings, (ShellModel)window.DataContext);
    }

    private static void WaitFor(Func<bool> done, string message) =>
        Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(20)), message);

    private static string PictureHash(ThemeItem item)
    {
        var bitmap = (BitmapSource)item.Thumbnail;
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return Convert.ToHexString(SHA256.HashData(pixels));
    }

    private static void SeedNetMode(string dir, string value)
    {
        var store = new SettingsStore(dir);
        store.Model.Set("net.unitMode", JsonValue.Create(value));
        store.Save();
    }

    private static MainWindowHost ComposeHost(string dir) =>
        MainWindowHost.Compose(dir, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);

    // Breadth-first walk over OpenTurzx objects (fields) and WPF logical children; returns the first instance of T.
    private static T? FindInstance<T>(object? root) where T : class
    {
        if (root is null) return null;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<(object Obj, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            (object obj, int depth) = queue.Dequeue();
            if (obj is T hit) return hit;
            if (depth >= 6 || !seen.Add(obj)) continue;
            foreach (object? child in Children(obj))
                if (child is not null) queue.Enqueue((child, depth + 1));
        }
        return null;
    }

    private static IEnumerable<object?> Children(object obj)
    {
        if (obj is System.Windows.DependencyObject dob)
            foreach (object? c in System.Windows.LogicalTreeHelper.GetChildren(dob)) yield return c;
        if (obj.GetType().Namespace?.StartsWith("OpenTurzx", StringComparison.Ordinal) != true) yield break;
        foreach (FieldInfo f in obj.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
            yield return f.GetValue(obj);
        }
    }
}
