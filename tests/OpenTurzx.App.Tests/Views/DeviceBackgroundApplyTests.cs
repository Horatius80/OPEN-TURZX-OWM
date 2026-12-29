// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T808 (A-045 slice 2): the picked background picture goes through the adjust step to the sink and the preview.
// Both seams are always armed, so no real file or adjust dialog is ever opened.
[Collection("Views")]
public class DeviceBackgroundApplyTests
{
    private const string DeviceA = "dev-1";
    private const string DeviceB = "dev-2";
    private const string ThemeId = "t808";
    private const string ButtonId = "DevDetail.Btn.Background";
    private const string FormatKey = "dev.sub.err.format";

    private static readonly Color Red = Color.FromRgb(0xFF, 0, 0);
    private static readonly Color Green = Color.FromRgb(0, 0xFF, 0);
    private static readonly Color Blue = Color.FromRgb(0, 0, 0xFF);

    private sealed class Sink : ILiveDeviceSink
    {
        public Dictionary<string, (string ThemeId, byte[] Png)> Held { get; } = new();
        public Dictionary<string, (string ThemeId, string Name, byte[] Video, byte[] Still)> Videos { get; } = new();
        public int Applies;
        public int VideoApplies;

        public bool ApplyBackgroundVideo(string id, string themeId, string fileName, byte[] video, byte[] still)
        {
            VideoApplies++;
            Videos[id] = (themeId, fileName, video, still);
            Held[id] = (themeId, still);
            return true;
        }

        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }

        public void ApplyTheme(string id, string? themeId)
        {
            if (!string.IsNullOrEmpty(themeId)) Held.Remove(id);
        }

        public bool ApplyBackground(string id, string themeId, byte[] png)
        {
            Applies++;
            Held[id] = (themeId, png);
            return true;
        }

        public byte[]? BackgroundOf(string id, string themeId) =>
            Held.TryGetValue(id, out var h) && h.ThemeId == themeId ? h.Png : null;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Func<string, string?>? _previousFolderOf = ThemeThumbnails.FolderOf;

        public string Temp { get; } = Directory.CreateTempSubdirectory("t808-").FullName;
        public UiSession Ui { get; } = new();
        public Sink Sink { get; } = new();
        public FakeDialogService Notices { get; } = new();
        public List<(int Width, int Height)> Adjusts { get; } = new();
        public MainWindow Window { get; }
        public DeviceListViewModel Devices { get; }
        public ShellModel Shell => (ShellModel)Window.DataContext;

        public Fixture()
        {
            var folder = Directory.CreateDirectory(Path.Combine(Temp, ThemeId)).FullName;
            File.WriteAllText(Path.Combine(folder, "theme.json"),
                "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#A0B0C0\",\"elements\":[]}");
            ThemeThumbnails.FolderOf = k => Path.Combine(Temp, k);

            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
            var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
            InfoLoc.Shared = loc;
            var dialogs = new FakeDialogService();
            var store = new FakeDeviceSettingsStore();
            foreach (var id in new[] { DeviceA, DeviceB })
            {
                store.Seed(id, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, ThemeId,
                    Array.Empty<ScheduleRowDto>(), HideData: false));
            }
            var source = new FakeDeviceSource(
                new DeviceInfo(DeviceA, "TURZX 88inch", DeviceConnectionState.Connected, 0),
                new DeviceInfo(DeviceB, "TURZX 88inch", DeviceConnectionState.Connected, 0));
            Devices = new DeviceListViewModel(source, dialogs, store, Sink, new FakeDebounceClock());
            var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary(ThemeId), dialogs);
            var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
            var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
            Window = (MainWindow)Ui.ShowOffscreen(() => new MainWindow(Devices, themes, settings, weather, loc) { Width = 1140, Height = 800, NoticeDialogs = Notices });
            UiNavigation.InvokeControl(Ui, Window, "Nav.Device");
            Run(() => Devices.Select(0));
        }

        public void Run(Action action) => Ui.Invoke(() =>
        {
            action();
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });

        public string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(Temp, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        // Picks the file, answers the adjust step with result and clicks the real Background button.
        public void Pick(string path, byte[]? result)
        {
            Run(() =>
            {
                Window.BackgroundPickOverride = () => path;
                Window.BackgroundAdjustOverride = (_, w, h) => { Adjusts.Add((w, h)); return result; };
                var button = Assert.Single(Walk((FrameworkElement)Window.Content).OfType<FrameworkElement>(), e => AutomationProperties.GetAutomationId(e) == ButtonId);
                ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
            });
            Run(() => { });
        }

        // Picks a video with every video seam armed, so no progress or adjust dialog is shown and no ffmpeg runs.
        public int PickVideo(string path, FakeHost host, VideoTransform? transform, Action<Window, int>? onProgress = null)
        {
            var shows = 0;
            Run(() =>
            {
                Window.BackgroundVideoHostOverride = host;
                Window.BackgroundVideoAdjustOverride = (_, w, h) => { Adjusts.Add((w, h)); return transform; };
                Window.BackgroundProgressShowOverride = w => { onProgress?.Invoke(w, ++shows); if (onProgress is null) shows++; return null; };
            });
            Pick(path, null);
            return shows;
        }

        public (Color? Override, Color Shown) Preview() => Ui.Invoke(() =>
        {
            var item = Assert.Single(Shell.ThemeItems);
            return (item.PreviewOverride is BitmapSource o ? Centre(o) : (Color?)null, Centre((BitmapSource)item.Thumbnail));
        });

        private static IEnumerable<DependencyObject> Walk(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                yield return c;
                foreach (var x in Walk(c)) yield return x;
            }
        }

        private static Color Centre(BitmapSource bmp)
        {
            var px = new byte[4];
            bmp.CopyPixels(new Int32Rect(bmp.PixelWidth / 2, bmp.PixelHeight / 2, 1, 1), px, 4, 0);
            return Color.FromRgb(px[2], px[1], px[0]);
        }

        public void Dispose()
        {
            Ui.Dispose();
            ThemeThumbnails.FolderOf = _previousFolderOf;
            Directory.Delete(Temp, recursive: true);
        }
    }

    private static byte[] Png(Color color)
    {
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, (byte)255);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4)));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllBytes);

    private sealed class FakeHost : IVideoToolHost
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
        private int _probes;
        private int _ffmpegRuns;

        public IProgress<double>? Progress { get; set; }
        public List<string> Outputs { get; } = new();
        public int ConvertExit;
        public int StillExit;
        public int SrcW = 320, SrcH = 240, ResW = 64, ResH = 64;
        public byte[] Converted = Mp4(1);
        public Queue<byte[]> Stills = new(new[] { Png(Red), Png(Green) });
        public int GateRun;
        public ManualResetEventSlim Gate { get; } = new();

        public FakeHost(bool tools = true)
        {
            if (!tools) return;
            _files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            _files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        public int Converts => Outputs.Count(o => !o.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return new VideoToolOutput(0, _probes++ == 0 ? SrcW + "x" + SrcH + "\r\n" : ResW + "x" + ResH + "\r\n", "");
            if (++_ffmpegRuns == GateRun) Gate.Wait(TimeSpan.FromSeconds(10));
            var output = args[^2];
            Outputs.Add(output);
            var still = output.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            var exit = still ? StillExit : ConvertExit;
            if (exit != 0) return new VideoToolOutput(exit, "", "boom");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, still ? (Stills.Count > 1 ? Stills.Dequeue() : Stills.Peek()) : Converted);
            _files.Add(output);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => _files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static byte[] Mp4(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    private static void AssertRunDirsDeleted(FakeHost host)
    {
        Assert.NotEmpty(host.Outputs);
        Assert.All(host.Outputs, o => Assert.False(Directory.Exists(Path.GetDirectoryName(o)), o));
    }

    [Theory]
    [InlineData("clip.mp4")]
    [InlineData("CLIP.MP4")]
    [InlineData("anim.gif")]
    [InlineData("ANIM.GIF")]
    public void AcceptedVideo_IsConverted_ReachesSinkAndPreview_SourceUnchanged(string name)
    {
        using var f = new Fixture();
        var host = new FakeHost();
        var path = f.Write(name, Mp4(7));

        f.PickVideo(path, host, new VideoTransform());

        Assert.Equal((64, 64), Assert.Single(f.Adjusts));
        Assert.Equal(1, f.Sink.VideoApplies);
        var held = f.Sink.Videos[DeviceA];
        Assert.Equal(ThemeId, held.ThemeId);
        Assert.Matches("^" + Regex.Escape(name) + "[0-9]{8}[.]mp4$", held.Name);
        Assert.Equal(Mp4(1), held.Video);
        Assert.Equal(Png(Green), held.Still);
        Assert.Equal((Green, Green), f.Preview());
        Assert.Equal(1, host.Converts);
        Assert.Empty(f.Notices.Requests);
        Assert.Equal(Mp4(7), File.ReadAllBytes(path));
        AssertRunDirsDeleted(host);
    }

    [Fact]
    public void CanvasSizedMp4_IdentityTransform_IsNotConverted_KeepsSourceName()
    {
        using var f = new Fixture();
        var host = new FakeHost { SrcW = 64, SrcH = 64 };
        var path = f.Write("clip.mp4", Mp4(7));

        f.PickVideo(path, host, new VideoTransform());

        Assert.Equal(1, f.Sink.VideoApplies);
        var held = f.Sink.Videos[DeviceA];
        Assert.Equal("clip.mp4", held.Name);
        Assert.Equal(Mp4(7), held.Video);
        Assert.Equal(0, host.Converts);
        Assert.Equal(Mp4(7), File.ReadAllBytes(path));
        AssertRunDirsDeleted(host);
    }

    [Fact]
    public void CancelledVideoAdjust_ChangesNothing_AndDeletesRunDirectory()
    {
        using var f = new Fixture();
        var host = new FakeHost();

        f.PickVideo(f.Write("clip.mp4", Mp4(7)), host, null);

        Assert.Single(f.Adjusts);
        Assert.Equal(0, host.Converts);
        Assert.Equal(0, f.Sink.VideoApplies + f.Sink.Applies);
        Assert.Null(f.Preview().Override);
        Assert.Empty(f.Notices.Requests);
        AssertRunDirsDeleted(host);
    }

    [Theory]
    [InlineData(1, false)] // Cancel button during the still
    [InlineData(1, true)]  // window close during the still
    [InlineData(2, false)] // Cancel button during the convert
    [InlineData(2, true)]  // window close during the convert
    public void CancelledProgress_ChangesNothing_AndDeletesRunDirectory(int step, bool close)
    {
        using var f = new Fixture();
        var host = new FakeHost { GateRun = step };

        var shows = f.PickVideo(f.Write("clip.mp4", Mp4(7)), host, new VideoTransform(), (w, n) =>
        {
            if (n != step) return;
            Assert.IsType<VideoProgressWindow>(w);
            if (close) w.Close();
            else ((Button)w.FindName("CancelButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            host.Gate.Set();
        });

        Assert.Equal(step, shows);
        Assert.Equal(0, f.Sink.VideoApplies + f.Sink.Applies);
        Assert.Null(f.Preview().Override);
        Assert.Empty(f.Notices.Requests);
        AssertRunDirsDeleted(host);
    }

    [Theory]
    [InlineData("convert")]
    [InlineData("still")]
    [InlineData("size")]
    [InlineData("tools")]
    public void FailedVideo_ShowsOneNotice_AndKeepsThePreviousBackground(string failure)
    {
        using var f = new Fixture();
        f.Pick(f.Write("pick.png", Png(Red)), Png(Blue));
        var host = new FakeHost(tools: failure != "tools");
        if (failure == "convert") host.ConvertExit = 1;
        if (failure == "still") host.StillExit = 1;
        if (failure == "size") (host.ResW, host.ResH) = (480, 1920);

        f.PickVideo(f.Write("clip.mp4", Mp4(7)), host, new VideoTransform());

        var notice = Assert.Single(f.Notices.Requests);
        Assert.Equal("dev.sub.err.video", notice.Message);
        Assert.Equal(0, f.Sink.VideoApplies);
        Assert.Equal(1, f.Sink.Applies);
        Assert.Equal(Png(Blue), f.Sink.Held[DeviceA].Png);
        Assert.Equal(Blue, f.Preview().Override);
        if (failure == "tools") Assert.Empty(host.Outputs);
        else AssertRunDirsDeleted(host);
    }

    [Fact]
    public void AcceptedPicture_ReachesSinkAndPreview_SecondPickReplaces_LibraryUnchanged()
    {
        using var f = new Fixture();
        var folder = Path.Combine(f.Temp, ThemeId);
        var before = Snapshot(folder);
        var picked = f.Write("pick.png", Png(Red));
        var green = Png(Green);

        f.Pick(picked, green);

        Assert.Equal((64, 64), Assert.Single(f.Adjusts));
        Assert.Equal((ThemeId, green), f.Sink.Held[DeviceA]);
        Assert.Equal((Green, Green), f.Preview());

        f.Pick(picked, Png(Blue));

        Assert.Equal((Blue, Blue), f.Preview());
        Assert.Empty(f.Notices.Requests);
        var after = Snapshot(folder);
        Assert.Equal(before.Keys, after.Keys);
        Assert.All(before, kv => Assert.Equal(kv.Value, after[kv.Key]));
    }

    [Fact]
    public void CancelledAdjust_ChangesNothing()
    {
        using var f = new Fixture();

        f.Pick(f.Write("pick.png", Png(Red)), null);

        Assert.Single(f.Adjusts);
        Assert.Equal(0, f.Sink.Applies);
        Assert.Null(f.Preview().Override);
        Assert.Empty(f.Notices.Requests);
    }

    [Theory]
    [InlineData("garbage.png", new byte[] { 1, 2, 3, 4, 5 })]
    [InlineData("empty.png", new byte[0])]
    [InlineData("missing.png", null)]
    public void UnreadableFile_ShowsFormatNotice_WithoutAdjust(string name, byte[]? content)
    {
        using var f = new Fixture();
        var path = content is null ? Path.Combine(f.Temp, name) : f.Write(name, content);

        f.Pick(path, Png(Green));

        Assert.Equal(FormatKey, Assert.Single(f.Notices.Requests).Message);
        Assert.Empty(f.Adjusts);
        Assert.Equal(0, f.Sink.Applies);
        Assert.Null(f.Preview().Override);
    }

    [Fact]
    public void OtherDevice_DoesNotShowThePicture_AndThemeApplyRestoresLibraryImage()
    {
        using var f = new Fixture();
        f.Pick(f.Write("pick.png", Png(Red)), Png(Green));
        Assert.Equal(Green, f.Preview().Override);

        f.Run(() => f.Devices.Select(1));
        Assert.Null(f.Preview().Override);

        f.Run(() => f.Devices.Select(0));
        Assert.Equal(Green, f.Preview().Override);

        f.Run(() =>
        {
            f.Sink.ApplyTheme(DeviceA, ThemeId);
            f.Window.ShowSettings();
        });
        Assert.Null(f.Preview().Override);
    }
}
