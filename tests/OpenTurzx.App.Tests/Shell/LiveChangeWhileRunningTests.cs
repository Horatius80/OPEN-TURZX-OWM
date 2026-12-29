// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests;

// T934: every unlocked setting changed on one running session, then reconnect and stop/start.
public sealed class LiveChangeWhileRunningTests : IDisposable
{
    private const string Id = "Wch:SER-1";
    private const int PanelW = 640, PanelH = 480; // panel of the fake 0x5722 device
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF, Green = 0xFF00FF00, Yellow = 0xFFFFFF00,
        White = 0xFFFFFFFF, Black = 0xFF000000;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "t934-" + Guid.NewGuid().ToString("N"));
    private readonly string _settingsDir;
    private readonly string _library;
    private readonly ManualScheduler _scheduler = new();
    private readonly Clock _clock = new();
    private readonly List<string> _ops = new();
    private readonly List<byte[]> _frames = new();
    private readonly List<DeviceCandidate> _present = new();
    private readonly DeviceSessionManager _sessions;
    private readonly SessionLiveDeviceSink _sink;
    private readonly DevicesJsonDeviceSettingsStore _store;

    public LiveChangeWhileRunningTests()
    {
        _settingsDir = Path.Combine(_root, "settings");
        _library = Path.Combine(_root, "library");
        Directory.CreateDirectory(_settingsDir);
        WriteTheme("A", Red, Blue);
        WriteTheme("B", Green, Yellow);
        var settings = new SettingsStore(_settingsDir);
        settings.Load();
        settings.Model.Set("themes.libraryDir", JsonValue.Create(_library));
        settings.SetDeviceField(Id, "activeThemeId", JsonValue.Create("A"));
        settings.SetDeviceField(Id, "brightness", JsonValue.Create(40));
        settings.SetDeviceField(Id, "rotation", JsonValue.Create(0));
        settings.Save();

        var provider = new DeviceSessionConfigProvider(_settingsDir, _library);
        _store = new DevicesJsonDeviceSettingsStore(_settingsDir, provider);
        _present.Add(new DeviceCandidate(TransportChoice.Wch, 0x1A86, 0x5722, "SER-1", "addr-a"));
        var runtime = new DeviceRuntime(() => _present.ToArray(), _ => new Link(_ops, _frames), _scheduler);
        var renderer = new OpenThemeRenderer(new OpenTurzx.App.Imaging.WicImageDecoder());
        _sessions = new DeviceSessionManager(runtime, provider.Get,
            (doc, _) => new ThemeFrameSource(doc, renderer, new NoData(), () => new DateTime(2026, 1, 1)),
            _scheduler, _clock);
        _sink = new SessionLiveDeviceSink(runtime, _sessions, _settingsDir);
        runtime.StartDiscovery();
        Run();
    }

    public void Dispose()
    {
        _sessions.Dispose();
        Directory.Delete(_root, true);
    }

    [Fact]
    public void Brightness_LiveChange_ReachesLink()
    {
        AssertShows(Red, Blue);
        Live(() => ChangeBrightness(75));
        Assert.Contains("brightness:75", _ops);
        AssertShows(Red, Blue);
    }

    [Fact]
    public void Rotation_LiveChange_ReachesLinkAndRedraws()
    {
        Live(() => ChangeDisplay(180, 0));
        Assert.Contains("rotation:180", _ops);
        Assert.NotEmpty(_frames);
        AssertShows(Red, Blue);
    }

    [Fact]
    public void Flip_LiveChange_KeepsHostFrameNotMirrored()
    {
        // T963 (user decision 2026-12-25): panel content is never mirrored. In the default device
        // rotation mode the panel turns the picture itself, so host frames stay as authored.
        Live(() => ChangeDisplay(0, 1));
        AssertShows(Red, Blue);
    }

    [Fact]
    public void Background_LiveChange_ShowsImage()
    {
        Live(() => Assert.True(_sink.ApplyBackground(Id, "A", Png(White, Black))));
        AssertShows(White, Black);
    }

    [Fact]
    public void Theme_LiveSwitch_ShowsNewTheme()
    {
        Live(() => ChangeTheme("B"));
        AssertShows(Green, Yellow);
    }

    [Fact]
    public void Theme_ChangedOnDisk_ApplyAgain_ShowsNewContent()
    {
        AssertShows(Red, Blue);
        Live(() => { WriteTheme("A", Yellow, White); _sink.ApplyTheme(Id, "A"); });
        AssertShows(Yellow, White);
    }

    [Fact]
    public void AllChangesInARow_ThenReconnectAndStopStart_KeepNewestValues()
    {
        Live(() => ChangeBrightness(75));
        Assert.Contains("brightness:75", _ops);
        Live(() => ChangeDisplay(180, 0));
        Assert.Contains("rotation:180", _ops);
        Live(() => ChangeDisplay(180, 1));
        AssertShows(Red, Blue);
        Live(() => Assert.True(_sink.ApplyBackground(Id, "A", Png(White, Black))));
        AssertShows(White, Black);
        Live(() => ChangeTheme("B"));
        AssertShows(Green, Yellow);
        Live(() => { WriteTheme("B", White, Red); _sink.ApplyTheme(Id, "B"); });
        AssertShows(White, Red);

        // reconnect: the device vanishes from the scan and returns
        DeviceCandidate device = _present[0];
        _present.Clear();
        Run();
        Assert.False(_sink.IsRunning(Id));
        Clear();
        _present.Add(device);
        Run();
        AssertNewestValues();

        _sink.StopRun(Id);
        Assert.False(_sink.IsRunning(Id));
        Assert.Contains("stopvideo", _ops); // control: a real stop is visible on this link
        Clear();
        Run();
        Assert.DoesNotContain("send", _ops);
        Assert.True(_sink.StartRun(Id));
        Run();
        AssertNewestValues();
    }

    private void AssertNewestValues()
    {
        Assert.True(_sink.IsRunning(Id));
        Assert.NotEmpty(_frames); // the new session must send its own full frame, not rely on a cached one
        Assert.Contains("brightness:75", _ops);
        Assert.DoesNotContain("brightness:40", _ops);
        Assert.Contains("rotation:180", _ops);
        Assert.DoesNotContain("rotation:0", _ops);
        AssertShows(White, Red);
    }

    private void Live(Action change)
    {
        Clear();
        change();
        Run();
        Assert.True(_sink.IsRunning(Id));
        Assert.DoesNotContain("stopvideo", _ops);
        Assert.DoesNotContain("poweroff", _ops);
        Assert.DoesNotContain("close", _ops);
    }

    private void Clear()
    {
        _ops.Clear();
        _frames.Clear();
    }

    private void Run()
    {
        for (int i = 0; i < 8; i++)
        {
            _clock.MonotonicMs += 2000;
            _scheduler.TickAll();
        }
    }

    // Same order as the device page: persist, then call the live sink.
    private void Persist(Func<DeviceSettingsDto, DeviceSettingsDto> edit) => _store.Save(Id, edit(_store.Load(Id)));

    private void ChangeBrightness(int percent)
    {
        Persist(d => d with { Brightness = percent });
        _sink.ApplyBrightness(Id, percent);
    }

    private void ChangeDisplay(int rotation, int flip)
    {
        Persist(d => d with { Rotation = rotation, Flip = flip });
        _sink.ApplyDisplay(Id, rotation, flip);
    }

    private void ChangeTheme(string themeId)
    {
        Persist(d => d with { ActiveThemeId = themeId });
        _sink.ApplyTheme(Id, themeId);
    }

    // Left and right sample pixels of the last full frame sent to the link.
    private void AssertShows(uint left, uint right)
    {
        if (_frames.Count > 0) _lastShown = Sample(_frames[^1]);
        Assert.NotNull(_lastShown);
        Assert.Equal((left, right), _lastShown!.Value);
    }

    private (uint, uint)? _lastShown;

    private static (uint, uint) Sample(byte[] payload)
    {
        // A full frame is raw little-endian BGRA at canvas size (DeltaEncoder.MakeFull).
        const int w = PanelW, h = PanelH;
        Assert.Equal(w * h * 4, payload.Length);
        int row = h / 2 * w;
        return (BitConverter.ToUInt32(payload, (row + w / 4) * 4), BitConverter.ToUInt32(payload, (row + w * 3 / 4) * 4));
    }

    private static byte[] Png(uint left, uint right)
    {
        const int w = PanelW, h = PanelH;
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = i % w < w / 2 ? left : right;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4)));
        var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private void WriteTheme(string id, uint left, uint right)
    {
        var doc = SessionLiveDeviceSink.WithBackground(new OpenThemeDocument { Name = id, Canvas = new OpenCanvas { Width = PanelW, Height = PanelH } }, Png(left, right));
        string dir = Path.Combine(_library, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        zip.ExtractToDirectory(dir);
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs { get; set; } }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Handle> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var handle = new Handle(tick);
            _ticks.Add(handle);
            return handle;
        }

        public void TickAll()
        {
            foreach (Handle h in _ticks.ToArray()) if (!h.Disposed) h.Tick();
        }

        private sealed class Handle(Action tick) : IDisposable
        {
            public Action Tick { get; } = tick;
            public bool Disposed { get; private set; }
            public void Dispose() => Disposed = true;
        }
    }

    private sealed class Link(List<string> ops, List<byte[]> frames) : IDeviceLink, IVideoStopLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public bool StopVideo() { ops.Add("stopvideo"); return true; }
        public int MinPeriodMs => 0;
        public bool Open() { ops.Add("open"); return true; }
        public void Close() => ops.Add("close");
        public bool SetBrightness(int percent) { ops.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { ops.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { ops.Add("poweroff"); return true; }
        public bool Wake() { ops.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            ops.Add("send");
            if (kind == FrameDecisionKind.Full) frames.Add(payload);
            return true;
        }
    }
}
