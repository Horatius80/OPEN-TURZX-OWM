// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T12c: value-level proof that the live device-frame path honours net.unitMode (replaces the literal-grep guard).
// Hidden desktop only: MainWindowHost is composed with noActivate=true; no input APIs, no screen capture.
[Collection("Views")]
public sealed class NetUnitLivePathValueTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t12c-net-" + Guid.NewGuid().ToString("N"));

    public NetUnitLivePathValueTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class NoSched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }

    [Fact]
    public void ComposedNetUnitSource_FollowsSettingsViewModel_BitsThenBytes()
    {
        var rt = new DeviceRuntime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException(), new NoSched());
        var sm = new DeviceSessionManager(rt, _ => null, (_, _) => throw new InvalidOperationException(), new NoSched(), new Clock());
        var devices = new ComposedDevices(rt, sm);
        Assert.Equal(NetUnitMode.Bytes, devices.NetUnitSource());
        // T1599: Show() posts to the Application's thread, so the session must be that thread. An existing settings.json
        // keeps the first-run import picker from opening there for real.
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":1}""");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            MainWindowHost host = MainWindowHost.Compose(_dir, "en", noActivate: true, autostart: null, devices: devices, useRealLibrary: false);
            host.Show();
            FieldInfo? f = typeof(MainWindowHost).GetField("_settingsVm", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(f);
            var settings = f!.GetValue(host) as SettingsViewModel;
            Assert.NotNull(settings);

            settings!.NetUnitMode = NetUnitMode.Bits;
            Assert.Equal(NetUnitMode.Bits, devices.NetUnitSource());
            settings.NetUnitMode = NetUnitMode.Bytes;
            Assert.Equal(NetUnitMode.Bytes, devices.NetUnitSource());
            host.Hide(); // the shared session does not hide untracked windows
            return true;
        });
        devices.Dispose();
    }
}

// T12c iter2: the renderer wiring in DeviceRuntimeComposer.Compose (NetModeSource = composedRef?.NetUnitSource()).
// The renderer is a closure local reachable only via the session factory: reflection + delegate-result assert.
public sealed class DeviceRendererNetModeWiringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t12c-rnd-" + Guid.NewGuid().ToString("N"));

    public DeviceRendererNetModeWiringTests() { Directory.CreateDirectory(Path.Combine(_dir, "library")); }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class NoSched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }
    private sealed class NoUsb : IUsbDeviceEnumerator { public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>(); }
    private sealed class NoHid : IHidEnumerator { public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>(); }
    private sealed class NoSerial : ISerialPortEnumerator { public IEnumerable<SerialPortEntry> Enumerate() => Array.Empty<SerialPortEntry>(); }

    [Fact]
    public void ComposedRenderer_NetModeSource_FollowsComposedNetUnitSource_BitsThenBytes()
    {
        ComposedDevices devices = DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new NoSerial(),
            HidEnumerator = new NoHid(),
            SerialPortFactory = _ => throw new InvalidOperationException(),
            ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
            SettingsDir = _dir,
            LibraryRoot = Path.Combine(_dir, "library"),
            Scheduler = new NoSched(),
            Clock = new Clock(),
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        });
        try
        {
            FieldInfo? ff = typeof(DeviceSessionManager).GetField("_sourceFactory", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(ff);
            var factory = (Func<OpenThemeDocument, FrameRenderOptions, IFrameSource>?)ff!.GetValue(devices.Sessions);
            Assert.NotNull(factory);
            IFrameSource src = factory!(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 8, Height = 8 } }, new FrameRenderOptions());
            var tfs = Assert.IsType<ThemeFrameSource>(src);
            FieldInfo? rf = typeof(ThemeFrameSource).GetField("_renderer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(rf);
            var renderer = (OpenTurzx.Core.Render.OpenThemeRenderer?)rf!.GetValue(tfs);
            Assert.NotNull(renderer);
            Func<NetUnitMode>? source = renderer!.NetModeSource;
            Assert.NotNull(source);

            NetUnitMode current = NetUnitMode.Bytes;
            devices.NetUnitSource = () => current;
            Assert.Equal(NetUnitMode.Bytes, source!());
            current = NetUnitMode.Bits;
            Assert.Equal(NetUnitMode.Bits, source());
            current = NetUnitMode.Bytes;
            Assert.Equal(NetUnitMode.Bytes, source());
        }
        finally { devices.Dispose(); }
    }
}

// T12c: ShellActions.DownloadLog zip characterization (edge cases not covered by ShellActionsS21Tests).
public sealed class ShellActionsDownloadLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t12c-log-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _notes = new();

    public ShellActionsDownloadLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class P : IFilePicker { public string? PickFile(string filter) => null; }
    private sealed class L : IExternalLauncher { public void OpenFolder(string path) { } public void OpenUrl(string url) { } }
    private sealed class W : IWindowFactory { public void ShowSettingsImport(SettingsImportViewModel vm) { } public void ShowWeather() { } }
    private sealed class U : IUpdateCheck { public System.Threading.Tasks.Task CheckNowAsync() => System.Threading.Tasks.Task.CompletedTask; }
    private sealed class S : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new InvalidOperationException();
        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new InvalidOperationException();
    }

    private ShellActions Sut(string logDir, string? target) =>
        new ShellActions(new P(), new L(), new W(), new U(), new S(), _dir, logDir, savePath: _ => target, notify: _notes.Add);

    private string LogDirWith(params string[] names)
    {
        string d = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(d);
        foreach (string n in names) File.WriteAllText(Path.Combine(d, n), "x");
        return d;
    }

    private static List<string> Entries(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        return z.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void OnlyAppLogs_AreZipped_OtherFilesExcluded()
    {
        string logs = LogDirWith("app-1.log", "app-2.log", "other.txt", "app.txt", "other.log");
        string target = Path.Combine(_dir, "o.zip");
        Sut(logs, target).DownloadLog();
        Assert.Equal(new[] { "app-1.log", "app-2.log" }, Entries(target));
        Assert.Empty(_notes);
    }

    [Fact]
    public void NoLogs_WritesValidEmptyZip()
    {
        string target = Path.Combine(_dir, "e.zip");
        Sut(LogDirWith("other.txt"), target).DownloadLog();
        Assert.True(File.Exists(target));
        Assert.Empty(Entries(target));
    }

    [Fact]
    public void MissingLogDir_WritesEmptyZip_NoThrow()
    {
        string target = Path.Combine(_dir, "m.zip");
        Sut(Path.Combine(_dir, "nope"), target).DownloadLog();
        Assert.Empty(Entries(target));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NullOrEmptySavePath_WritesNothing_NoNotify(string? target)
    {
        Sut(LogDirWith("app-1.log"), target).DownloadLog();
        Assert.Empty(_notes);
        Assert.Empty(Directory.GetFiles(_dir, "*.zip"));
    }

    [Fact]
    public void TargetInMissingDir_NotifiesLogError_NoLeftover()
    {
        string target = Path.Combine(_dir, "gone", "x.zip");
        Sut(LogDirWith("app-1.log"), target).DownloadLog();
        Assert.Equal(new[] { "set.log.error" }, _notes);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void ExistingTarget_IsOverwritten()
    {
        string target = Path.Combine(_dir, "w.zip");
        File.WriteAllText(target, "stale not a zip");
        Sut(LogDirWith("app-1.log"), target).DownloadLog();
        Assert.Equal(new[] { "app-1.log" }, Entries(target));
    }
}
